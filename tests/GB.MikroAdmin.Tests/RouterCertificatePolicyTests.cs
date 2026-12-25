using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GB.MikroAdmin.Core.Services;
using Xunit;

namespace GB.MikroAdmin.Tests;

public sealed class RouterCertificatePolicyTests
{
    [Fact]
    public void Validate_rejects_a_missing_certificate()
    {
        Assert.False(RouterCertificatePolicy.Validate("router.local", null, SslPolicyErrors.None));
    }

    [Fact]
    public void Validate_rejects_a_name_mismatch_before_building_the_chain()
    {
        using var certificate = CreateCertificate("router.local", "router.local");

        Assert.False(RouterCertificatePolicy.Validate(
            "router.local", certificate, SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    [Fact]
    public void Validate_rejects_a_certificate_whose_chain_is_not_trusted()
    {
        // El SAN coincide, pero el certificado es autofirmado: la cadena debe rechazarlo.
        using var certificate = CreateCertificate("router.local", "router.local");

        Assert.False(RouterCertificatePolicy.Validate("router.local", certificate, SslPolicyErrors.None));
    }

    [Theory]
    [InlineData("router.local")]
    [InlineData("ROUTER.LOCAL")]
    [InlineData("192.168.88.1")]
    public void HostnameMatches_accepts_the_dns_and_ip_names_from_the_certificate(string host)
    {
        using var certificate = CreateCertificate("router.local", "router.local", "192.168.88.1");

        Assert.True(RouterCertificatePolicy.HostnameMatches(certificate, host));
    }

    [Theory]
    [InlineData("other.local")]
    [InlineData("192.168.88.2")]
    public void HostnameMatches_rejects_a_different_host(string host)
    {
        using var certificate = CreateCertificate("router.local", "router.local", "192.168.88.1");

        Assert.False(RouterCertificatePolicy.HostnameMatches(certificate, host));
    }

    [Fact]
    public void HostnameMatches_rejects_an_invalid_host()
    {
        using var certificate = CreateCertificate("router.local", "router.local");

        Assert.False(RouterCertificatePolicy.HostnameMatches(certificate, "no es un host"));
        Assert.False(RouterCertificatePolicy.HostnameMatches(certificate, string.Empty));
    }

    [Fact]
    public void HostnameMatches_accepts_a_single_wildcard_label()
    {
        using var certificate = CreateCertificate("example.local", "*.example.local");

        Assert.True(RouterCertificatePolicy.HostnameMatches(certificate, "wifi.example.local"));
        Assert.False(RouterCertificatePolicy.HostnameMatches(certificate, "a.b.example.local"));
    }

    [Fact]
    public void Evaluate_reports_a_missing_certificate()
    {
        var evaluation = RouterCertificatePolicy.Evaluate("router.local", null, SslPolicyErrors.None);

        Assert.False(evaluation.IsTrusted);
        Assert.False(evaluation.HasCertificate);
        Assert.Contains(evaluation.Issues, issue => issue.Contains("certificado", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Evaluate_reports_the_reason_an_untrusted_certificate_is_rejected()
    {
        using var certificate = CreateCertificate("router.local", "router.local");

        var evaluation = RouterCertificatePolicy.Evaluate("router.local", certificate, SslPolicyErrors.None);

        Assert.False(evaluation.IsTrusted);
        Assert.True(evaluation.HasCertificate);
        Assert.True(evaluation.HostnameMatches);
        Assert.False(evaluation.ChainTrusted);
        Assert.NotEmpty(evaluation.ChainStatuses);
        Assert.Contains(evaluation.ChainStatuses, status =>
            status.Status is X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain);
        Assert.NotEmpty(evaluation.Issues);
    }

    [Fact]
    public void Subject_alternative_names_are_extracted_from_the_certificate()
    {
        using var certificate = CreateCertificate("router.local", "router.local", "192.168.88.1");

        var names = RouterCertificatePolicy.GetSubjectAlternativeNames(certificate);

        Assert.Contains("router.local", names);
        Assert.Contains("192.168.88.1", names);
    }

    [Fact]
    public void Evaluate_accepts_a_self_signed_certificate_whose_sha256_fingerprint_is_trusted_explicitly()
    {
        using var certificate = CreateCertificate("router.local", "router.local");
        var fingerprint = RouterCertificatePolicy.GetSha256Fingerprint(certificate);

        // Se acepta aunque el nombre no coincida y la cadena no sea de confianza: la huella es
        // la identidad que el usuario confió, y se permiten espacios, dos puntos y minúsculas.
        var formatted = string.Join(":", Enumerable.Range(0, fingerprint.Length / 2)
            .Select(index => fingerprint.Substring(index * 2, 2))).ToLowerInvariant();
        var evaluation = RouterCertificatePolicy.Evaluate(
            "192.168.88.1",
            certificate,
            SslPolicyErrors.RemoteCertificateNameMismatch,
            trustedThumbprint: $" {formatted} ");

        Assert.True(evaluation.IsTrusted);
        Assert.True(evaluation.IsExplicitlyTrusted);
        Assert.False(evaluation.HostnameMatches);
        Assert.Empty(evaluation.Issues);
        Assert.Equal(fingerprint, evaluation.CertificateSha256);
        Assert.True(RouterCertificatePolicy.Validate(
            "192.168.88.1", certificate, SslPolicyErrors.RemoteCertificateNameMismatch, fingerprint));
    }

    [Fact]
    public void Evaluate_rejects_a_certificate_that_does_not_match_the_trusted_fingerprint()
    {
        using var certificate = CreateCertificate("router.local", "router.local");
        using var otherCertificate = CreateCertificate("router.local", "router.local");
        var otherFingerprint = RouterCertificatePolicy.GetSha256Fingerprint(otherCertificate);

        var evaluation = RouterCertificatePolicy.Evaluate(
            "router.local",
            certificate,
            SslPolicyErrors.None,
            trustedThumbprint: otherFingerprint);

        Assert.False(evaluation.IsTrusted);
        Assert.False(evaluation.IsExplicitlyTrusted);
        Assert.Contains(evaluation.Issues,
            issue => issue.Contains("huella SHA-256", StringComparison.OrdinalIgnoreCase)
                     && issue.Contains("no coincide", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Evaluate_rejects_a_malformed_trusted_fingerprint()
    {
        using var certificate = CreateCertificate("router.local", "router.local");

        var evaluation = RouterCertificatePolicy.Evaluate(
            "router.local",
            certificate,
            SslPolicyErrors.None,
            trustedThumbprint: "no-es-una-huella");

        Assert.False(evaluation.IsTrusted);
        Assert.False(evaluation.IsExplicitlyTrusted);
        Assert.Contains(evaluation.Issues, issue => issue.Contains("formato SHA-256", StringComparison.Ordinal));
    }

    private static X509Certificate2 CreateCertificate(string commonName, params string[] alternativeNames)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={commonName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));

        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in alternativeNames)
        {
            if (IPAddress.TryParse(name, out var address))
                san.AddIpAddress(address);
            else
                san.AddDnsName(name);
        }

        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
    }
}
