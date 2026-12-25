using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace GB.MikroAdmin.Core.Services;

/// <summary>Resultado detallado de evaluar un certificado contra la política de confianza.</summary>
public sealed record RouterCertificateEvaluation(
    bool IsTrusted,
    bool HasCertificate,
    bool HostnameMatches,
    bool ChainTrusted,
    IReadOnlyList<string> Issues,
    IReadOnlyList<X509ChainStatus> ChainStatuses,
    string? CertificateSha256 = null,
    bool IsExplicitlyTrusted = false);

/// <summary>
/// Política de confianza del certificado del router. Falla cerrado: exige nombre coincidente,
/// cadena de confianza y consulta de revocación en línea. Se aplica al socket TLS que autentica
/// las credenciales, no a un handshake aparte.
/// </summary>
public static class RouterCertificatePolicy
{
    private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";
    private const string SubjectAlternativeNameOid = "2.5.29.17";

    /// <summary>
    /// Valida el certificado que entrega <c>SslStream</c>. Los errores de nombre y ausencia de
    /// certificado se rechazan de inmediato; el resto de la cadena se reconstruye aquí porque el
    /// handshake de tik4net no comprueba revocación.
    /// </summary>
    public static bool Validate(
        string host,
        X509Certificate? certificate,
        SslPolicyErrors errors,
        string? trustedThumbprint = null)
        => Evaluate(host, certificate, errors, false, trustedThumbprint).IsTrusted;

    /// <summary>
    /// Evalúa el certificado y devuelve el motivo concreto de cada rechazo. Con
    /// <paramref name="buildChainWhenHostnameDiffers"/> en <c>true</c> también construye la cadena
    /// cuando el nombre no coincide, para que el diagnóstico muestre todos los problemas a la vez.
    /// <paramref name="trustedThumbprint"/> es la huella SHA-256 confiada explícitamente por el
    /// usuario: si coincide con el certificado presentado, se acepta sin exigir cadena ni nombre.
    /// </summary>
    public static RouterCertificateEvaluation Evaluate(
        string host,
        X509Certificate? certificate,
        SslPolicyErrors errors,
        bool buildChainWhenHostnameDiffers = false,
        string? trustedThumbprint = null)
    {
        var issues = new List<string>();

        if (certificate is null)
        {
            issues.Add("El router no presentó ningún certificado TLS.");
            return new RouterCertificateEvaluation(false, false, false, false, issues, []);
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            issues.Add("El host está vacío; no se puede comprobar el nombre del certificado.");
            return new RouterCertificateEvaluation(false, true, false, false, issues, []);
        }

        if (certificate is not X509Certificate2 certificate2)
        {
            using var copy = new X509Certificate2(certificate);
            return EvaluateCore(copy, host, errors, buildChainWhenHostnameDiffers, issues, trustedThumbprint);
        }

        return EvaluateCore(certificate2, host, errors, buildChainWhenHostnameDiffers, issues, trustedThumbprint);
    }

    /// <summary>Huella SHA-256 del certificado en hexadecimal mayúsculas, sin separadores.</summary>
    public static string GetSha256Fingerprint(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
    }

    /// <summary>
    /// Limpia una huella escrita por el usuario (quita espacios, dos puntos y guiones) y la pasa
    /// a mayúsculas. Devuelve <c>null</c> si está vacía.
    /// </summary>
    public static string? NormalizeFingerprint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Trim()
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
    }

    internal static bool HostnameMatches(X509Certificate2 certificate, string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        try
        {
            return certificate.MatchesHostname(host, allowWildcards: true, allowCommonName: true);
        }
        catch (ArgumentException)
        {
            // Un host con formato inválido nunca debe considerarse coincidente.
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Nombres DNS e IP declarados en la extensión SAN del certificado.</summary>
    public static IReadOnlyList<string> GetSubjectAlternativeNames(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        var names = new List<string>();
        try
        {
            var extension = certificate.Extensions[SubjectAlternativeNameOid];
            if (extension is null)
                return names;

            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER);
            var sequence = reader.ReadSequence();
            while (sequence.HasData)
            {
                var tag = sequence.PeekTag();
                if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 2)
                {
                    names.Add(sequence.ReadCharacterString(
                        UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 2)));
                }
                else if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue == 7)
                {
                    var bytes = sequence.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 7));
                    if (bytes.Length is 4 or 16)
                        names.Add(new IPAddress(bytes).ToString());
                }
                else
                {
                    sequence.ReadEncodedValue();
                }
            }
        }
        catch (AsnContentException)
        {
            // Un SAN mal formado no aporta nombres; el certificado seguirá sin coincidir.
        }

        return names;
    }

    /// <summary>Traduce un estado de la cadena de certificados a una explicación legible.</summary>
    public static string DescribeChainStatus(X509ChainStatus status)
    {
        var detail = status.StatusInformation?.Trim();
        var description = status.Status switch
        {
            X509ChainStatusFlags.UntrustedRoot => "La CA raíz no es de confianza en este dispositivo.",
            X509ChainStatusFlags.PartialChain => "La cadena está incompleta: falta un certificado intermedio.",
            X509ChainStatusFlags.NotTimeValid => "El certificado está vencido o aún no es válido.",
            X509ChainStatusFlags.NotTimeNested => "Las fechas del certificado y de su emisor no son coherentes.",
            X509ChainStatusFlags.Revoked => "El certificado está revocado.",
            X509ChainStatusFlags.NotSignatureValid => "La firma del certificado no es válida.",
            X509ChainStatusFlags.NotValidForUsage => "El certificado no es válido para autenticación de servidor TLS (serverAuth).",
            X509ChainStatusFlags.RevocationStatusUnknown => "No se pudo determinar si el certificado está revocado (CRL/OCSP).",
            X509ChainStatusFlags.OfflineRevocation => "No se pudo consultar en línea el servidor de revocación (CRL/OCSP).",
            X509ChainStatusFlags.Cyclic => "La cadena de certificados contiene un ciclo.",
            X509ChainStatusFlags.ExplicitDistrust => "El certificado está marcado explícitamente como no confiable.",
            X509ChainStatusFlags.InvalidBasicConstraints => "Las restricciones básicas del certificado no son válidas.",
            X509ChainStatusFlags.InvalidExtension => "El certificado contiene una extensión con formato inválido.",
            X509ChainStatusFlags.InvalidPolicyConstraints => "Las restricciones de política del certificado no son válidas.",
            X509ChainStatusFlags.InvalidNameConstraints => "Las restricciones de nombres del certificado no son válidas.",
            X509ChainStatusFlags.HasNotSupportedNameConstraint => "El certificado usa una restricción de nombres no soportada.",
            X509ChainStatusFlags.HasNotDefinedNameConstraint => "El certificado declara una restricción de nombres no definida.",
            X509ChainStatusFlags.HasNotPermittedNameConstraint => "El certificado incumple una restricción de nombres permitidos.",
            X509ChainStatusFlags.HasExcludedNameConstraint => "El certificado incumple una restricción de nombres excluidos.",
            X509ChainStatusFlags.HasNotSupportedCriticalExtension => "El certificado contiene una extensión crítica no soportada.",
            X509ChainStatusFlags.HasWeakSignature => "El certificado usa un algoritmo de firma débil.",
            X509ChainStatusFlags.NoIssuanceChainPolicy => "El certificado no cumple la política de emisión esperada.",
            _ => "La cadena de confianza no es válida.",
        };

        return string.IsNullOrWhiteSpace(detail) ? description : $"{description} ({detail})";
    }

    private static RouterCertificateEvaluation EvaluateCore(
        X509Certificate2 certificate,
        string host,
        SslPolicyErrors errors,
        bool buildChainWhenHostnameDiffers,
        List<string> issues,
        string? trustedThumbprint)
    {
        var certificateAvailable = (errors & SslPolicyErrors.RemoteCertificateNotAvailable) == 0;
        var handshakeNameOk = (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0;
        var hostnameMatches = certificateAvailable && handshakeNameOk && HostnameMatches(certificate, host);
        var sha256 = GetSha256Fingerprint(certificate);

        var expected = NormalizeFingerprint(trustedThumbprint);
        if (expected is not null)
        {
            if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit))
            {
                issues.Add(
                    "La huella confiada no tiene el formato SHA-256 esperado (64 caracteres hexadecimales).");
                return new RouterCertificateEvaluation(false, true, hostnameMatches, false, issues, [], sha256);
            }

            if (string.Equals(expected, sha256, StringComparison.OrdinalIgnoreCase))
            {
                // Confianza explícita: el usuario decidió aceptar exactamente este certificado.
                // La identidad la garantiza la huella, no la CA ni el nombre del host.
                return new RouterCertificateEvaluation(
                    true, true, hostnameMatches, false, [], [], sha256, IsExplicitlyTrusted: true);
            }

            issues.Add("La huella SHA-256 del certificado no coincide con la huella confiada.");
        }

        if (!certificateAvailable)
        {
            issues.Add("El handshake TLS informó de que el router no presentó certificado.");
        }
        else if (!hostnameMatches)
        {
            var names = GetSubjectAlternativeNames(certificate);
            var listed = names.Count > 0 ? string.Join(", ", names) : "sin entradas SAN";
            issues.Add($"El nombre «{host}» no coincide con el certificado (SAN: {listed}).");
        }

        var now = DateTime.Now;
        var timeValid = now >= certificate.NotBefore && now <= certificate.NotAfter;
        if (!timeValid)
        {
            issues.Add(now < certificate.NotBefore
                ? $"El certificado aún no es válido (válido desde {certificate.NotBefore:yyyy-MM-dd HH:mm})."
                : $"El certificado está vencido (venció el {certificate.NotAfter:yyyy-MM-dd HH:mm}).");
        }

        IReadOnlyList<X509ChainStatus> statuses = [];
        var chainTrusted = false;

        if (certificateAvailable && (hostnameMatches || buildChainWhenHostnameDiffers))
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
            chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
            chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(10);
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthenticationOid));

            try
            {
                chainTrusted = chain.Build(certificate);
                statuses = chain.ChainStatus
                    .Where(status => status.Status != X509ChainStatusFlags.NoError)
                    .ToArray();
            }
            catch (CryptographicException exception)
            {
                issues.Add($"No se pudo construir la cadena de confianza: {exception.Message}");
            }

            if (!chainTrusted)
            {
                if (statuses.Count == 0)
                    issues.Add("La cadena de confianza del certificado no es válida o no se pudo comprobar la revocación.");
                else
                    foreach (var status in statuses)
                        issues.Add(DescribeChainStatus(status));
            }
        }

        // Un certificado fuera de vigencia nunca es confiable, aunque la plataforma no lo marque.
        var isTrusted = certificateAvailable
            && hostnameMatches
            && timeValid
            && chainTrusted
            && issues.Count == 0;

        return new RouterCertificateEvaluation(
            isTrusted, certificateAvailable, hostnameMatches, chainTrusted, issues, statuses, sha256);
    }
}
