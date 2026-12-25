using System.Net.Sockets;
using System.Security.Authentication;
using GB.MikroAdmin.Core.Models;
using GB.MikroAdmin.Core.Services;
using tik4net;

namespace GB.MikroAdmin.Services;

/// <summary>
/// Abre la sesión real de tik4net. Es el único punto del programa que referencia tipos de
/// la librería; antes se usaba <c>Type.GetType</c> + <c>dynamic</c>, lo que eliminaba el
/// tipado y el IntelliSense sin aportar ninguna ventaja, ya que la dependencia sigue existiendo.
/// </summary>
public sealed class Tik4NetSessionFactory : ITikSessionFactory
{
    public async Task<ITikSession> OpenAsync(RouterSettings settings, CancellationToken cancellationToken)
    {
        RouterCertificateEvaluation? certificateEvaluation = null;
        var callbackInvoked = false;

        var setup = new TikConnectionSetup(
            TikRouterAddress.FromHost(settings.Host),
            settings.UserName,
            settings.Password)
        {
            Port = settings.Port,
            AllowInvalidCertificate = false,
            // tik4net autentica con checkCertificateRevocation desactivado. El callback toma el
            // control del mismo socket que envía las credenciales y exige nombre, cadena y
            // revocación en línea; reemplaza al handshake de comprobación separado.
            CertificateValidationCallback = (_, certificate, _, errors) =>
            {
                callbackInvoked = true;
                certificateEvaluation = RouterCertificatePolicy.Evaluate(
                    settings.Host,
                    certificate,
                    errors,
                    trustedThumbprint: settings.TrustedCertificateThumbprint);
                return certificateEvaluation.IsTrusted;
            }
        };

        ITikConnection connection;
        try
        {
            connection = await setup.CreateAsync(TikConnectionType.ApiSsl, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is AuthenticationException or TikConnectionSSLErrorException)
        {
            var detail = BuildTlsFailureMessage(settings, callbackInvoked, certificateEvaluation, exception);
            throw new AuthenticationException(detail, exception);
        }
        catch (TikConnectionLoginException exception)
        {
            throw new AuthenticationException(
                $"El router rechazó el usuario o la contraseña de «{settings.Host}:{settings.Port}».", exception);
        }
        catch (Exception exception) when (IsConnectionException(exception))
        {
            throw new IOException(
                $"No se pudo conectar con «{settings.Host}:{settings.Port}»: {DescribeConnectionFailure(exception)}", exception);
        }

        return new Tik4NetSession(connection);
    }

    private static string BuildTlsFailureMessage(
        RouterSettings settings,
        bool callbackInvoked,
        RouterCertificateEvaluation? evaluation,
        Exception exception)
    {
        var target = $"{settings.Host}:{settings.Port}";
        if (!callbackInvoked || evaluation is null || !evaluation.HasCertificate)
        {
            var raw = FindInner<AuthenticationException>(exception)?.Message ?? exception.Message;
            return $"No se pudo establecer TLS con «{target}»: el router rechazó el handshake sin presentar un certificado ({raw}). " +
                   "En RouterOS suele ocurrir cuando api-ssl no tiene certificado asignado y solo ofrece cifrados " +
                   "anonymous Diffie-Hellman que .NET no acepta. Asigna un certificado a api-ssl o pulsa " +
                   "«Probar conexión TLS» en esta pantalla para ver el diagnóstico completo.";
        }

        var issues = evaluation.Issues.Count > 0
            ? string.Join(" ", evaluation.Issues)
            : "El certificado no cumple la política de confianza.";
        return $"No se pudo validar el certificado TLS de «{target}»: {issues} " +
               "Pulsa «Probar conexión TLS» en esta pantalla para ver el detalle.";
    }

    private static bool IsConnectionException(Exception exception)
        => exception is SocketException
            or IOException
            or TikConnectionException
            or TikConnectionNotOpenException
            or TikConnectionReceiveTimeoutException
            or TikConnectionResponseIncompleteException
            or TikCommandFatalException
            or ObjectDisposedException;

    private static string DescribeConnectionFailure(Exception exception)
    {
        if (FindInner<SocketException>(exception) is { } socket)
        {
            return socket.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "el puerto está cerrado o api-ssl no está habilitado.",
                SocketError.TimedOut => "tiempo de espera agotado (host inaccesible o firewall).",
                SocketError.HostUnreachable or SocketError.NetworkUnreachable =>
                    "no se puede llegar al host; revisa la IP, la red o el firewall.",
                SocketError.HostNotFound => "no se pudo resolver el nombre del host.",
                SocketError.ConnectionReset => "el router cerró la conexión.",
                _ => $"{socket.SocketErrorCode}: {socket.Message}",
            };
        }

        if (FindInner<IOException>(exception) is { } io)
            return io.Message;

        return exception.Message;
    }

    private static T? FindInner<T>(Exception exception) where T : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is T match)
                return match;
        }

        return null;
    }

    private sealed class Tik4NetSession(ITikConnection connection) : ITikSession
    {
        // La conexión admite un comando en vuelo; el refresco automático y un lote en curso
        // pueden solaparse ahora que nada corre en el hilo de UI.
        private readonly SemaphoreSlim _gate = new(1, 1);

        public async Task<IReadOnlyList<ITikRow>> ListAsync(string command, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                // tik4net expone una API mayormente síncrona; se aparta del hilo de UI para no bloquearlo.
                return await Task.Run<IReadOnlyList<ITikRow>>(() =>
                {
                    try
                    {
                        var rows = new List<ITikRow>();
                        foreach (var item in connection.CreateCommandAndParameters(command).ExecuteList())
                            rows.Add(new Tik4NetRow(item));
                        return rows;
                    }
                    catch (Exception exception) when (IsConnectionFailure(exception))
                    {
                        // "Connection has not been opened.." y similares significan que la sesión
                        // ya no sirve (cambio de red, router reiniciado): se traducen para que la
                        // UI vuelva al login en vez de mostrar el mensaje de tik4net.
                        throw new RouterConnectionException("Se perdió la conexión con el router.", exception);
                    }
                }, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task ExecuteAsync(string command, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await Task.Run(() =>
                {
                    var arguments = parameters.SelectMany(pair => new[] { pair.Key, pair.Value }).ToArray();
                    try
                    {
                        connection.CreateCommandAndParameters(command, arguments).ExecuteNonQuery();
                    }
                    catch (TikAlreadyHaveSuchItemException exception)
                    {
                        throw new RouterWriteException(
                            RouterWriteFailureKind.Duplicate, "El código ya existe en el router.", exception);
                    }
                    catch (TikCommandTrapException exception) when (IsPermissionTrap(exception))
                    {
                        throw new RouterWriteException(
                            RouterWriteFailureKind.Permission,
                            "El usuario del router no tiene permisos para crear tickets.", exception);
                    }
                    catch (TikConnectionLoginException exception)
                    {
                        throw new RouterWriteException(
                            RouterWriteFailureKind.Authentication, "El router rechazó las credenciales.", exception);
                    }
                    catch (TikCommandTrapException exception)
                    {
                        // En tik4net el motivo real del rechazo está en Message; CodeDescription es la
                        // categoría y en RouterOS 6 suele ser el genérico "category not provided".
                        var detail = exception.Message?.Trim();
                        if (string.IsNullOrWhiteSpace(detail))
                            detail = exception.CodeDescription?.Trim();
                        throw new RouterWriteException(
                            RouterWriteFailureKind.Router,
                            string.IsNullOrWhiteSpace(detail)
                                ? "El router rechazó la operación."
                                : $"El router rechazó la operación: {detail}",
                            exception);
                    }
                    catch (Exception exception) when (IsConnectionFailure(exception))
                    {
                        throw new RouterWriteException(
                            RouterWriteFailureKind.Connection, "Se perdió la conexión con el router.", exception);
                    }
                }, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public ValueTask DisposeAsync()
        {
            connection.Close();
            connection.Dispose();
            return ValueTask.CompletedTask;
        }

        private static bool IsPermissionTrap(TikCommandTrapException exception)
        {
            var text = $"{exception.CodeDescription} {exception.Message}";
            return text.Contains("not permitted", StringComparison.OrdinalIgnoreCase)
                || text.Contains("missing policy", StringComparison.OrdinalIgnoreCase)
                || text.Contains("permission", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsConnectionFailure(Exception exception)
            => exception is TikConnectionException
                or TikConnectionNotOpenException
                or TikConnectionReceiveTimeoutException
                or TikConnectionResponseIncompleteException
                or TikCommandFatalException
                or IOException
                or SocketException
                or ObjectDisposedException;
    }

    private sealed class Tik4NetRow(ITikReSentence sentence) : ITikRow
    {
        public string GetString(string field) => GetStringOrNull(field) ?? string.Empty;

        public string? GetStringOrNull(string field)
            => sentence.GetResponseFieldOrDefault(field, null) is { Length: > 0 } value ? value : null;

        // RouterOS devuelve los booleanos como "true"/"false" y los ausentes como "".
        public bool GetBool(string field)
            => string.Equals(GetStringOrNull(field), "true", StringComparison.OrdinalIgnoreCase);

        public int GetInt(string field, int fallback)
            => int.TryParse(GetStringOrNull(field), out var value) ? value : fallback;
    }
}
