using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GB.MikroAdmin.Core.Services;
using Xunit;

namespace GB.MikroAdmin.Tests;

public sealed class RouterTlsDiagnosticsTests
{
    [Theory]
    [InlineData("", 8729)]
    [InlineData("https://192.168.88.1", 8729)]
    [InlineData("192.168.88.1:8729", 8729)]
    [InlineData("192.168.88.1", 0)]
    public async Task Reports_invalid_target_without_touching_the_network(string host, int port)
    {
        var report = await RouterTlsDiagnostics.RunAsync(host, port, TimeSpan.FromSeconds(2));

        Assert.False(report.TcpConnected);
        Assert.False(report.Succeeded);
        Assert.Equal(RouterTlsCheckStatus.Failed, Assert.Single(report.Checks).Status);
        Assert.NotEmpty(report.Recommendation);
        Assert.Contains("Destino:", report.ToText());
    }

    [Fact]
    public async Task Reports_handshake_failure_without_certificate()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            // Registro de alerta TLS: fatal (2), handshake_failure (40).
            await stream.WriteAsync(new byte[] { 0x15, 0x03, 0x03, 0x00, 0x02, 0x02, 0x28 });
            await stream.FlushAsync();
        });

        try
        {
            var report = await RouterTlsDiagnostics.RunAsync("127.0.0.1", port, TimeSpan.FromSeconds(5));

            Assert.True(report.TcpConnected);
            Assert.False(report.TlsHandshakeCompleted);
            Assert.False(report.CertificateReceived);
            Assert.False(report.PolicyAccepted);
            Assert.NotNull(report.TlsError);
            Assert.Contains(report.Checks, c => c.Name == "Handshake TLS" && c.Status == RouterTlsCheckStatus.Failed);
            Assert.Contains("api-ssl", report.Recommendation, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("certificado", report.Recommendation, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("HandshakeFailure", report.ToText(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await StopAsync(listener, server);
        }
    }

    [Fact]
    public async Task Reports_an_untrusted_self_signed_certificate_with_its_details()
    {
        using var certificate = CreateCertificate("router.local", "router.local", "127.0.0.1");
        var (listener, server, port) = StartTlsServer(certificate);

        try
        {
            var report = await RouterTlsDiagnostics.RunAsync("127.0.0.1", port, TimeSpan.FromSeconds(10));

            Assert.True(report.TcpConnected);
            Assert.True(report.TlsHandshakeCompleted);
            Assert.True(report.CertificateReceived);
            Assert.NotNull(report.CertificateSubject);
            Assert.Contains("router.local", report.SubjectAlternativeNames);
            Assert.Contains("127.0.0.1", report.SubjectAlternativeNames);
            Assert.True(report.HostnameMatches);
            Assert.False(report.ChainTrusted);
            Assert.False(report.PolicyAccepted);
            Assert.False(report.Succeeded);
            Assert.NotEmpty(report.Problems);
            Assert.Contains(report.Checks, c => c.Name == "Cadena y revocación" && c.Status == RouterTlsCheckStatus.Failed);
            Assert.Contains("127.0.0.1", report.ToText());
            Assert.Contains("CA", report.Recommendation, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await StopAsync(listener, server);
        }
    }

    [Fact]
    public async Task Reports_a_hostname_mismatch()
    {
        using var certificate = CreateCertificate("other.local", "other.local");
        var (listener, server, port) = StartTlsServer(certificate);

        try
        {
            var report = await RouterTlsDiagnostics.RunAsync("127.0.0.1", port, TimeSpan.FromSeconds(10));

            Assert.True(report.TlsHandshakeCompleted);
            Assert.True(report.CertificateReceived);
            Assert.False(report.HostnameMatches);
            Assert.False(report.PolicyAccepted);
            Assert.Contains(report.Problems, problem => problem.Contains("no coincide", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("SAN", report.Recommendation, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await StopAsync(listener, server);
        }
    }

    [Fact]
    public async Task Accepts_a_self_signed_certificate_when_its_fingerprint_is_explicitly_trusted()
    {
        using var certificate = CreateCertificate("other.local", "other.local");
        var fingerprint = RouterCertificatePolicy.GetSha256Fingerprint(certificate);
        var (listener, server, port) = StartTlsServer(certificate, connections: 2);

        try
        {
            var rejected = await RouterTlsDiagnostics.RunAsync("127.0.0.1", port, TimeSpan.FromSeconds(10));
            Assert.False(rejected.Succeeded);
            Assert.False(rejected.ExplicitlyTrusted);
            Assert.Equal(fingerprint, rejected.CertificateSha256);

            var accepted = await RouterTlsDiagnostics.RunAsync(
                "127.0.0.1", port, TimeSpan.FromSeconds(10), fingerprint);
            Assert.True(accepted.Succeeded);
            Assert.True(accepted.ExplicitlyTrusted);
            Assert.True(accepted.PolicyAccepted);
            Assert.Empty(accepted.Problems);
            Assert.Contains(accepted.Checks, check =>
                check.Name == "Cadena y revocación" && check.Status == RouterTlsCheckStatus.Skipped);
            Assert.Contains(accepted.Checks, check =>
                check.Name == "Nombre del host (SAN)" && check.Status == RouterTlsCheckStatus.Warning);
            Assert.Contains(fingerprint, accepted.ToText());
            Assert.Contains("Confianza explícita por huella: sí", accepted.ToText());
        }
        finally
        {
            await StopAsync(listener, server);
        }
    }

    [Fact]
    public async Task Reports_when_the_presented_certificate_does_not_match_the_trusted_fingerprint()
    {
        using var certificate = CreateCertificate("router.local", "router.local", "127.0.0.1");
        using var otherCertificate = CreateCertificate("router.local", "router.local", "127.0.0.1");
        var otherFingerprint = RouterCertificatePolicy.GetSha256Fingerprint(otherCertificate);
        var (listener, server, port) = StartTlsServer(certificate);

        try
        {
            var report = await RouterTlsDiagnostics.RunAsync(
                "127.0.0.1", port, TimeSpan.FromSeconds(10), otherFingerprint);

            Assert.True(report.TlsHandshakeCompleted);
            Assert.False(report.Succeeded);
            Assert.False(report.ExplicitlyTrusted);
            Assert.Contains(report.Problems,
                problem => problem.Contains("no coincide", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("Olvidar certificado", report.Recommendation, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await StopAsync(listener, server);
        }
    }

    private static (TcpListener Listener, Task Server, int Port) StartTlsServer(
        X509Certificate2 certificate,
        int connections = 1)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            for (var index = 0; index < connections; index++)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync();
                }
                catch (Exception exception) when (exception is SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    break;
                }

                using (client)
                {
                    await using var ssl = new SslStream(client.GetStream(), false);
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = certificate,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    });

                    // Mantiene la conexión abierta hasta que el cliente termine de inspeccionar el certificado.
                    var buffer = new byte[1];
                    try
                    {
                        await ssl.ReadExactlyAsync(buffer);
                    }
                    catch (Exception exception) when (exception is IOException or AuthenticationException or SocketException)
                    {
                    }
                }
            }
        });
        return (listener, server, port);
    }

    private static async Task StopAsync(TcpListener listener, Task server)
    {
        listener.Stop();
        try
        {
            await server;
        }
        catch (Exception exception) when (exception is SocketException
                                          or ObjectDisposedException
                                          or InvalidOperationException
                                          or IOException
                                          or AuthenticationException)
        {
        }
    }

    private static X509Certificate2 CreateCertificate(string commonName, params string[] alternativeNames)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={commonName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in alternativeNames)
        {
            if (IPAddress.TryParse(name, out var address))
                san.AddIpAddress(address);
            else
                san.AddDnsName(name);
        }

        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));

        // Schannel (servidor TLS en Windows) no admite claves efímeras: el certificado debe
        // importarse con la clave persistida en el contenedor del usuario.
        var pfx = certificate.Export(X509ContentType.Pfx, "test");
        return X509CertificateLoader.LoadPkcs12(
            pfx,
            "test",
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
    }
}
