using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace GB.MikroAdmin.Core.Services;

public enum RouterTlsCheckStatus
{
    Ok,
    Warning,
    Failed,
    Skipped,
}

public sealed record RouterTlsCheck(string Name, RouterTlsCheckStatus Status, string Detail);

/// <summary>
/// Resultado de la sonda TLS: qué falló, con qué certificado y qué hacer al respecto. La sonda
/// no envía usuario ni contraseña; solo abre TCP y completa (o intenta) el handshake TLS.
/// </summary>
public sealed class RouterTlsReport
{
    public RouterTlsReport(string host, int port, DateTimeOffset timestamp)
    {
        Host = host;
        Port = port;
        Timestamp = timestamp;
    }

    public string Host { get; }
    public int Port { get; }
    public DateTimeOffset Timestamp { get; }
    public IReadOnlyList<string> ResolvedAddresses { get; init; } = [];
    public bool TcpConnected { get; init; }
    public long TcpElapsedMs { get; init; }
    public string? TcpError { get; init; }
    public bool TlsHandshakeCompleted { get; init; }
    public string? TlsProtocol { get; init; }
    public string? TlsError { get; init; }
    public bool CertificateReceived { get; init; }
    public string? CertificateSubject { get; init; }
    public string? CertificateIssuer { get; init; }
    public DateTime? CertificateNotBefore { get; init; }
    public DateTime? CertificateNotAfter { get; init; }
    public string? CertificateThumbprint { get; init; }
    public string? CertificateSha256 { get; init; }
    public string? CertificateSignature { get; init; }
    public string? CertificatePublicKey { get; init; }
    public IReadOnlyList<string> SubjectAlternativeNames { get; init; } = [];
    public bool? HostnameMatches { get; init; }
    public bool? ChainTrusted { get; init; }
    public bool ExplicitlyTrusted { get; init; }
    public bool PolicyAccepted { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
    public IReadOnlyList<RouterTlsCheck> Checks { get; init; } = [];
    public string Summary { get; init; } = string.Empty;
    public string Recommendation { get; init; } = string.Empty;

    /// <summary>TLS completado y certificado aceptado por la política de la app.</summary>
    public bool Succeeded => TlsHandshakeCompleted && PolicyAccepted;

    public string ToText()
    {
        var text = new StringBuilder();
        text.AppendLine("===== Diagnóstico TLS de Mikro Admin =====");
        text.AppendLine($"Fecha: {Timestamp:yyyy-MM-dd HH:mm:ss zzz}");
        text.AppendLine($"Destino: {Host}:{Port}");
        text.AppendLine($"Resultado: {(Succeeded ? "CORRECTO" : "CON PROBLEMAS")} — {Summary}");
        text.AppendLine();
        text.AppendLine("Pruebas:");
        foreach (var check in Checks)
            text.AppendLine($"  [{FormatStatus(check.Status)}] {check.Name}: {check.Detail}");

        if (CertificateReceived)
        {
            text.AppendLine();
            text.AppendLine("Certificado:");
            text.AppendLine($"  Subject: {CertificateSubject}");
            text.AppendLine($"  Issuer: {CertificateIssuer}");
            text.AppendLine($"  Validez: {CertificateNotBefore:yyyy-MM-dd HH:mm:ss} -> {CertificateNotAfter:yyyy-MM-dd HH:mm:ss}");
            text.AppendLine($"  SAN: {(SubjectAlternativeNames.Count > 0 ? string.Join(", ", SubjectAlternativeNames) : "(ninguno)")}");
            text.AppendLine($"  Huella SHA-256: {CertificateSha256}");
            text.AppendLine($"  Thumbprint (SHA-1): {CertificateThumbprint}");
            text.AppendLine($"  Confianza explícita por huella: {(ExplicitlyTrusted ? "sí" : "no")}");
            text.AppendLine($"  Firma: {CertificateSignature}");
            text.AppendLine($"  Clave: {CertificatePublicKey}");
        }

        if (Problems.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Problemas detectados:");
            foreach (var problem in Problems)
                text.AppendLine($"  - {problem}");
        }

        if (!string.IsNullOrWhiteSpace(Recommendation))
        {
            text.AppendLine();
            text.AppendLine("Recomendación:");
            text.AppendLine($"  {Recommendation}");
        }

        text.AppendLine();
        text.AppendLine("Nota: esta prueba solo valida la capa TLS y no envía usuario ni contraseña.");
        return text.ToString();
    }

    private static string FormatStatus(RouterTlsCheckStatus status) => status switch
    {
        RouterTlsCheckStatus.Ok => "OK",
        RouterTlsCheckStatus.Warning => "AVISO",
        RouterTlsCheckStatus.Failed => "FALLO",
        _ => "OMITIDO",
    };
}

/// <summary>
/// Sonda de diagnóstico TLS contra el router. Reproduce el mismo camino que usa la app al
/// conectar (TCP + SslStream + <see cref="RouterCertificatePolicy"/>) y devuelve un informe
/// legible con el detalle que normalmente se pierde en el mensaje de error.
/// </summary>
public static class RouterTlsDiagnostics
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(8);

    public static Task<RouterTlsReport> RunAsync(string host, int port, CancellationToken cancellationToken = default)
        => RunAsync(host, port, DefaultTimeout, null, cancellationToken);

    public static Task<RouterTlsReport> RunAsync(
        string host,
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => RunAsync(host, port, timeout, null, cancellationToken);

    public static Task<RouterTlsReport> RunAsync(
        string host,
        int port,
        string? trustedThumbprint,
        CancellationToken cancellationToken = default)
        => RunAsync(host, port, DefaultTimeout, trustedThumbprint, cancellationToken);

    public static async Task<RouterTlsReport> RunAsync(
        string host,
        int port,
        TimeSpan timeout,
        string? trustedThumbprint,
        CancellationToken cancellationToken = default)
    {
        host = (host ?? string.Empty).Trim();
        var timestamp = DateTimeOffset.Now;
        var checks = new List<RouterTlsCheck>();
        var problems = new List<string>();
        var resolved = new List<string>();

        RouterTlsReport FailBeforeTcp(string summary, string recommendation, string? tcpError = null) =>
            new(host, port, timestamp)
            {
                ResolvedAddresses = resolved,
                TcpError = tcpError,
                Checks = checks.ToArray(),
                Problems = problems.ToArray(),
                Summary = summary,
                Recommendation = recommendation,
            };

        var inputError = ValidateHost(host);
        if (inputError is not null)
        {
            checks.Add(new RouterTlsCheck("Datos de conexión", RouterTlsCheckStatus.Failed, inputError));
            return FailBeforeTcp(inputError, "Corrige el host y el puerto en la pantalla de conexión y vuelve a probar.");
        }

        if (port is < 1 or > 65535)
        {
            var detail = $"El puerto {port} no es válido; debe estar entre 1 y 65535.";
            checks.Add(new RouterTlsCheck("Datos de conexión", RouterTlsCheckStatus.Failed, detail));
            return FailBeforeTcp(detail, "Usa el puerto de API-SSL (normalmente 8729).");
        }

        checks.Add(new RouterTlsCheck("Datos de conexión", RouterTlsCheckStatus.Ok, $"Destino {host}:{port}."));

        // 1. Resolución de nombre.
        if (IPAddress.TryParse(host, out var literal))
        {
            resolved.Add(literal.ToString());
            checks.Add(new RouterTlsCheck("Resolución DNS", RouterTlsCheckStatus.Skipped, $"«{host}» ya es una dirección IP."));
        }
        else
        {
            try
            {
                using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                dnsCts.CancelAfter(timeout);
                var addresses = await Dns.GetHostAddressesAsync(host, dnsCts.Token);
                if (addresses.Length == 0)
                    throw new SocketException((int)SocketError.HostNotFound);

                resolved.AddRange(addresses.Select(address => address.ToString()).Distinct(StringComparer.OrdinalIgnoreCase));
                checks.Add(new RouterTlsCheck(
                    "Resolución DNS",
                    RouterTlsCheckStatus.Ok,
                    $"«{host}» resuelve a {string.Join(", ", resolved)}."));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                var detail = $"Tiempo de espera agotado al resolver «{host}».";
                checks.Add(new RouterTlsCheck("Resolución DNS", RouterTlsCheckStatus.Failed, detail));
                return FailBeforeTcp(detail, "Revisa que el nombre DNS sea correcto y que el dispositivo tenga conexión a la red.");
            }
            catch (Exception exception) when (exception is SocketException or ArgumentException)
            {
                var detail = exception is SocketException { SocketErrorCode: SocketError.HostNotFound }
                    ? $"No se encontró la dirección de «{host}»."
                    : $"No se pudo resolver «{host}»: {exception.Message}";
                checks.Add(new RouterTlsCheck("Resolución DNS", RouterTlsCheckStatus.Failed, detail));
                return FailBeforeTcp(detail, "Revisa el nombre DNS o escribe directamente la IP del router.");
            }
        }

        // 2. Conexión TCP al puerto del servicio.
        using var tcp = new TcpClient();
        var connectWatch = Stopwatch.StartNew();
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(timeout);
            await tcp.ConnectAsync(host, port, connectCts.Token);
            connectWatch.Stop();
            checks.Add(new RouterTlsCheck(
                "Conexión TCP",
                RouterTlsCheckStatus.Ok,
                $"Conectado a {tcp.Client.RemoteEndPoint} en {connectWatch.ElapsedMilliseconds} ms."));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var detail = $"Tiempo de espera agotado ({timeout.TotalSeconds:0.#} s) al conectar a {host}:{port}.";
            checks.Add(new RouterTlsCheck("Conexión TCP", RouterTlsCheckStatus.Failed, detail));
            return FailBeforeTcp(
                detail,
                "Comprueba que el dispositivo esté en la misma red que el router, que la IP sea correcta y que el firewall permita el puerto.",
                detail);
        }
        catch (SocketException exception)
        {
            var detail = exception.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => $"El puerto {port} está cerrado o api-ssl no está habilitado en el router.",
                SocketError.HostUnreachable or SocketError.NetworkUnreachable => $"No se puede llegar al router: {exception.Message}",
                SocketError.TimedOut => $"Tiempo de espera agotado al conectar a {host}:{port}.",
                SocketError.ConnectionReset => "El router cerró la conexión TCP inmediatamente.",
                _ => $"{exception.SocketErrorCode}: {exception.Message}",
            };
            checks.Add(new RouterTlsCheck("Conexión TCP", RouterTlsCheckStatus.Failed, detail));
            return FailBeforeTcp(
                "No se pudo conectar por TCP con el router.",
                "Verifica que api-ssl esté habilitado (/ip service print), que el puerto sea el correcto y que el firewall no lo bloquee.",
                detail);
        }
        catch (Exception exception)
        {
            var detail = $"{exception.GetType().Name}: {exception.Message}";
            checks.Add(new RouterTlsCheck("Conexión TCP", RouterTlsCheckStatus.Failed, detail));
            return FailBeforeTcp("No se pudo conectar por TCP con el router.", "Revisa la red y la configuración del router.", detail);
        }

        // 3. Handshake TLS y captura del certificado presentado.
        X509Certificate2? serverCertificate = null;
        RouterCertificateEvaluation? evaluation = null;
        SslPolicyErrors handshakeErrors = SslPolicyErrors.None;
        var callbackInvoked = false;
        var handshakeCompleted = false;
        string? tlsProtocol = null;
        string? tlsError = null;
        string? subject = null;
        string? issuer = null;
        DateTime? notBefore = null;
        DateTime? notAfter = null;
        string? thumbprint = null;
        string? sha256 = null;
        string? signature = null;
        string? publicKey = null;
        IReadOnlyList<string> subjectAlternativeNames = [];

        try
        {
            using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, certificate, _, errors) =>
            {
                callbackInvoked = true;
                handshakeErrors = errors;
                if (certificate is not null)
                {
                    serverCertificate?.Dispose();
                    serverCertificate = new X509Certificate2(certificate);
                }

                // Se acepta el certificado en la capa TLS solo para poder completar el handshake e
                // inspeccionarlo. La política real de la app se evalúa justo después y decide.
                return certificate is not null;
            });

            try
            {
                using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                tlsCts.CancelAfter(timeout);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.None,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                }, tlsCts.Token);

                handshakeCompleted = true;
                tlsProtocol = ssl.SslProtocol.ToString();
                checks.Add(new RouterTlsCheck("Handshake TLS", RouterTlsCheckStatus.Ok, $"Completado con {tlsProtocol}."));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                tlsError = $"Tiempo de espera agotado ({timeout.TotalSeconds:0.#} s) durante el handshake TLS.";
                checks.Add(new RouterTlsCheck("Handshake TLS", RouterTlsCheckStatus.Failed, tlsError));
            }
            catch (Exception exception) when (exception is AuthenticationException or IOException or SocketException)
            {
                tlsError = DescribeTlsException(exception);
                var detail = !callbackInvoked || serverCertificate is null
                    ? $"El router rechazó o cerró el handshake TLS sin presentar certificado ({tlsError})."
                    : $"El handshake TLS falló después de recibir el certificado ({tlsError}).";
                checks.Add(new RouterTlsCheck("Handshake TLS", RouterTlsCheckStatus.Failed, detail));
            }
            catch (Exception exception)
            {
                tlsError = $"{exception.GetType().Name}: {exception.Message}";
                checks.Add(new RouterTlsCheck("Handshake TLS", RouterTlsCheckStatus.Failed, tlsError));
            }

            if (serverCertificate is not null)
            {
                subject = serverCertificate.Subject;
                issuer = serverCertificate.Issuer;
                notBefore = serverCertificate.NotBefore;
                notAfter = serverCertificate.NotAfter;
                thumbprint = serverCertificate.Thumbprint;
                sha256 = RouterCertificatePolicy.GetSha256Fingerprint(serverCertificate);
                signature = serverCertificate.SignatureAlgorithm.FriendlyName ?? serverCertificate.SignatureAlgorithm.Value;
                publicKey = DescribePublicKey(serverCertificate);
                subjectAlternativeNames = RouterCertificatePolicy.GetSubjectAlternativeNames(serverCertificate);
                evaluation = RouterCertificatePolicy.Evaluate(
                    host,
                    serverCertificate,
                    handshakeErrors,
                    buildChainWhenHostnameDiffers: true,
                    trustedThumbprint: trustedThumbprint);

                checks.Add(new RouterTlsCheck(
                    "Certificado del servidor",
                    RouterTlsCheckStatus.Ok,
                    $"{subject} (emisor: {issuer})."));

                var now = DateTime.Now;
                if (now >= serverCertificate.NotBefore && now <= serverCertificate.NotAfter)
                {
                    checks.Add(new RouterTlsCheck(
                        "Vigencia del certificado",
                        RouterTlsCheckStatus.Ok,
                        $"Vigente del {serverCertificate.NotBefore:yyyy-MM-dd HH:mm} al {serverCertificate.NotAfter:yyyy-MM-dd HH:mm}."));
                }
                else
                {
                    checks.Add(new RouterTlsCheck(
                        "Vigencia del certificado",
                        RouterTlsCheckStatus.Failed,
                        now < serverCertificate.NotBefore
                            ? $"Aún no es válido (válido desde {serverCertificate.NotBefore:yyyy-MM-dd HH:mm})."
                            : $"Está vencido (venció el {serverCertificate.NotAfter:yyyy-MM-dd HH:mm})."));
                }

                if (evaluation.HostnameMatches)
                {
                    checks.Add(new RouterTlsCheck(
                        "Nombre del host (SAN)",
                        RouterTlsCheckStatus.Ok,
                        $"«{host}» coincide con el certificado."));
                }
                else
                {
                    var names = subjectAlternativeNames.Count > 0
                        ? string.Join(", ", subjectAlternativeNames)
                        : "ninguno";
                    checks.Add(new RouterTlsCheck(
                        "Nombre del host (SAN)",
                        evaluation.IsExplicitlyTrusted ? RouterTlsCheckStatus.Warning : RouterTlsCheckStatus.Failed,
                        evaluation.IsExplicitlyTrusted
                            ? $"«{host}» no coincide (SAN: {names}), pero se acepta porque la huella SHA-256 está confiada explícitamente."
                            : $"«{host}» no coincide; SAN del certificado: {names}."));
                }

                if (evaluation.IsExplicitlyTrusted)
                {
                    checks.Add(new RouterTlsCheck(
                        "Cadena y revocación",
                        RouterTlsCheckStatus.Skipped,
                        "Confianza explícita por huella SHA-256: no se exige cadena de CA ni revocación en línea."));
                }
                else if (evaluation.ChainTrusted)
                {
                    checks.Add(new RouterTlsCheck(
                        "Cadena y revocación",
                        RouterTlsCheckStatus.Ok,
                        "Cadena de confianza válida y revocación comprobada en línea."));
                }
                else
                {
                    var chainDetail = evaluation.ChainStatuses.Count > 0
                        ? string.Join(" ", evaluation.ChainStatuses
                            .Select(RouterCertificatePolicy.DescribeChainStatus)
                            .Distinct(StringComparer.Ordinal))
                        : "No se pudo construir una cadena de confianza válida.";
                    checks.Add(new RouterTlsCheck("Cadena y revocación", RouterTlsCheckStatus.Failed, chainDetail));
                }

                checks.Add(new RouterTlsCheck(
                    "Política de la app",
                    evaluation.IsTrusted ? RouterTlsCheckStatus.Ok : RouterTlsCheckStatus.Failed,
                    evaluation.IsTrusted
                        ? evaluation.IsExplicitlyTrusted
                            ? "El certificado coincide con la huella SHA-256 confiada explícitamente."
                            : "El certificado cumple la política de confianza de Mikro Admin."
                        : string.Join(" ", evaluation.Issues)));
                problems.AddRange(evaluation.Issues);
            }
            else
            {
                checks.Add(new RouterTlsCheck(
                    "Certificado del servidor",
                    RouterTlsCheckStatus.Failed,
                    "El router no presentó ningún certificado TLS."));
            }
        }
        finally
        {
            serverCertificate?.Dispose();
        }

        var certificateReceived = subject is not null;
        var policyAccepted = handshakeCompleted && evaluation?.IsTrusted == true;
        string summary;
        string recommendation;

        if (policyAccepted)
        {
            summary = evaluation?.IsExplicitlyTrusted == true
                ? $"TLS correcto: el certificado coincide con la huella SHA-256 confiada para «{host}»."
                : $"TLS correcto: el router presentó un certificado válido para «{host}».";
            recommendation =
                "El certificado es de confianza y el handshake TLS funciona. Si la conexión sigue fallando, " +
                "revisa usuario, contraseña, permisos del usuario del router y que api-ssl use el mismo certificado. " +
                "Esta prueba no envía credenciales.";
        }
        else if (!certificateReceived || !handshakeCompleted)
        {
            summary = certificateReceived
                ? "El handshake TLS falló después de recibir el certificado."
                : "El router no presentó certificado y rechazó o cerró el handshake TLS.";
            recommendation = certificateReceived
                ? BuildHandshakeFailureRecommendation(port)
                : BuildTlsFailureRecommendation(host, port);
        }
        else
        {
            var firstIssue = evaluation!.Issues.FirstOrDefault() ?? "el certificado no cumple la política de confianza.";
            summary = $"El certificado no cumple la política de confianza: {firstIssue}";
            recommendation = BuildCertificateRecommendation(host, evaluation, subjectAlternativeNames);
        }

        return new RouterTlsReport(host, port, timestamp)
        {
            ResolvedAddresses = resolved,
            TcpConnected = true,
            TcpElapsedMs = connectWatch.ElapsedMilliseconds,
            TlsHandshakeCompleted = handshakeCompleted,
            TlsProtocol = tlsProtocol,
            TlsError = tlsError,
            CertificateReceived = certificateReceived,
            CertificateSubject = subject,
            CertificateIssuer = issuer,
            CertificateNotBefore = notBefore,
            CertificateNotAfter = notAfter,
            CertificateThumbprint = thumbprint,
            CertificateSha256 = sha256,
            CertificateSignature = signature,
            CertificatePublicKey = publicKey,
            SubjectAlternativeNames = subjectAlternativeNames,
            HostnameMatches = evaluation?.HostnameMatches,
            ChainTrusted = evaluation?.ChainTrusted,
            ExplicitlyTrusted = evaluation?.IsExplicitlyTrusted == true,
            PolicyAccepted = policyAccepted,
            Problems = problems.ToArray(),
            Checks = checks.ToArray(),
            Summary = summary,
            Recommendation = recommendation,
        };
    }

    private static string? ValidateHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return "Escribe la IP o el nombre DNS del router.";
        if (host.Any(char.IsWhiteSpace))
            return "El host no puede contener espacios.";
        if (host.Contains("://", StringComparison.Ordinal))
            return "Escribe solo la IP o el nombre DNS, sin http:// ni https://.";
        if (IPAddress.TryParse(host, out _))
            return null;
        if (host.Contains('/') || host.Contains('\\') || host.Contains(':'))
            return "Escribe solo la IP o el nombre DNS, sin ruta ni :puerto (el puerto va en su propio campo).";
        return null;
    }

    private static string DescribeTlsException(Exception exception)
    {
        if (exception is AuthenticationException)
        {
            var message = exception.Message;
            return message.Contains("HandshakeFailure", StringComparison.OrdinalIgnoreCase)
                ? "alerta TLS HandshakeFailure"
                : message;
        }

        if (exception is IOException)
            return $"conexión cerrada durante el handshake ({exception.Message})";

        return exception.Message;
    }

    private static string DescribePublicKey(X509Certificate2 certificate)
    {
        try
        {
            if (certificate.PublicKey.GetRSAPublicKey() is { } rsa)
                return $"RSA {rsa.KeySize} bits";
            if (certificate.PublicKey.GetECDsaPublicKey() is { } ecdsa)
                return $"ECDSA {ecdsa.KeySize} bits";
            return certificate.PublicKey.Oid.FriendlyName ?? certificate.PublicKey.Oid.Value ?? "desconocida";
        }
        catch (CryptographicException)
        {
            return certificate.PublicKey.Oid.FriendlyName ?? "desconocida";
        }
    }

    private static string BuildTlsFailureRecommendation(string host, int port)
    {
        return "El router no presentó un certificado TLS. En RouterOS, api-ssl sin certificado asignado solo " +
               "ofrece cifrados anonymous Diffie-Hellman que .NET rechaza, y el handshake termina en HandshakeFailure. " +
               "Asigna un certificado al servicio (por ejemplo: /ip service set api-ssl certificate=<nombre> disabled=no), " +
               "comprueba con /ip service print detail y /certificate print detail, y verifica que el firewall permita " +
               $"el puerto {port}. El certificado debe ser de una CA de confianza (no autofirmado), estar vigente y " +
               $"contener «{host}» en su SAN. Si ya está asignado, comprueba que api-ssl esté habilitado y que el router " +
               "soporte TLS 1.2 o superior.";
    }

    private static string BuildHandshakeFailureRecommendation(int port)
    {
        return "El router presentó un certificado, pero el handshake TLS no se completó. Comprueba que api-ssl esté " +
               $"habilitado en el puerto {port}, que el firewall lo permita y que RouterOS soporte TLS 1.2 o superior. " +
               "Revisa también las versiones y cifrados TLS configurados en el router.";
    }

    private static string BuildCertificateRecommendation(
        string host,
        RouterCertificateEvaluation evaluation,
        IReadOnlyList<string> subjectAlternativeNames)
    {
        if (evaluation.Issues.Any(issue =>
                issue.Contains("huella SHA-256 del certificado no coincide", StringComparison.Ordinal)))
        {
            return "El certificado presentado no coincide con la huella confiada. Si cambiaste el certificado del " +
                   "router, pulsa «Olvidar certificado» y vuelve a confiar en el nuevo solo si lo reconoces.";
        }

        var parts = new List<string>();

        if (!evaluation.HostnameMatches)
        {
            var names = subjectAlternativeNames.Count > 0
                ? $"({string.Join(", ", subjectAlternativeNames)})"
                : "(sin entradas SAN)";
            parts.Add(
                $"Usa en «Host» un nombre que aparezca en el SAN del certificado {names} o emite un certificado " +
                $"que incluya «{host}» en su SAN.");
        }

        var chainText = string.Join(" ", evaluation.ChainStatuses.Select(status => status.Status.ToString()));
        if (chainText.Contains("UntrustedRoot", StringComparison.Ordinal)
            || chainText.Contains("PartialChain", StringComparison.Ordinal))
        {
            parts.Add(
                "Instala la CA emisora y los certificados intermedios en el almacén de confianza del dispositivo; " +
                "en Android las CA instaladas por el usuario no son confiables para la app salvo que se declaren " +
                "explícitamente en su configuración de red.");
        }

        if (chainText.Contains("NotTimeValid", StringComparison.Ordinal))
            parts.Add("Renueva el certificado: está vencido o aún no es válido.");

        if (chainText.Contains("Revocation", StringComparison.Ordinal)
            || chainText.Contains("OfflineRevocation", StringComparison.Ordinal))
        {
            parts.Add(
                "Publica CRL/OCSP accesibles desde el dispositivo: la app exige comprobar la revocación en línea.");
        }

        if (parts.Count == 0)
            parts.Add("Revisa el certificado asignado a api-ssl y la configuración de confianza del dispositivo.");

        return string.Join(" ", parts) +
               " Si el certificado es de tu propio router, pulsa «Confiar en este certificado» para aceptarlo " +
               "explícitamente por su huella SHA-256; la app solo confiará en ese certificado exacto.";
    }
}
