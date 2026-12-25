namespace GB.MikroAdmin.Services;

/// <summary>
/// Obtiene el nombre de la red Wi-Fi a la que está conectado el dispositivo. La implementación
/// es por plataforma; si el sistema no lo permite, devuelve null y la interfaz usa el respaldo.
/// </summary>
public interface IWifiSsidProvider
{
    Task<string?> GetCurrentSsidAsync(CancellationToken cancellationToken = default);
}

public sealed partial class WifiSsidProvider : IWifiSsidProvider
{
}
