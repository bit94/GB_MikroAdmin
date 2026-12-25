namespace GB.MikroAdmin.Core.Services;

/// <summary>
/// La sesión con el router ya no está disponible: el socket se cerró, cambió la red o el
/// router dejó de responder. La UI la usa para volver al inicio de sesión en lugar de mostrar
/// el mensaje técnico de la librería.
/// </summary>
public sealed class RouterConnectionException(
    string message,
    Exception? innerException = null)
    : Exception(message, innerException);
