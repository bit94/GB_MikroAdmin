using Android.Content;
using Android.Net;
using Android.Net.Wifi;
using GB.MikroAdmin.Core.Services;
using Microsoft.Maui.ApplicationModel;

namespace GB.MikroAdmin.Services;

public sealed partial class WifiSsidProvider
{
    public async Task<string?> GetCurrentSsidAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Desde Android 8.1 el SSID solo se entrega con permiso de ubicación y con la
            // ubicación activada. Si el usuario lo deniega se devuelve null sin romper el flujo.
            var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (status != PermissionStatus.Granted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            }

            if (status != PermissionStatus.Granted)
                return null;

            cancellationToken.ThrowIfCancellationRequested();
            return await MainThread.InvokeOnMainThreadAsync(ReadSsid);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ReadSsid()
    {
        var context = Platform.AppContext;

        // TransportInfo existe desde Android 10. En Android 13+ sin NEARBY_WIFI_DEVICES suele
        // devolver <unknown ssid>, así que si no da un SSID válido se prueba WifiManager.
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            var connectivity = (ConnectivityManager?)context.GetSystemService(Context.ConnectivityService);
            var network = connectivity?.ActiveNetwork;
            var capabilities = network is null ? null : connectivity?.GetNetworkCapabilities(network);
            if (capabilities?.TransportInfo is WifiInfo wifiInfo &&
                WifiSsidResolver.Normalize(wifiInfo.SSID) is { } fromTransport)
            {
                return fromTransport;
            }
        }

#pragma warning disable CA1422 // Respaldo para Android 8-9 y cuando ConnectivityManager devuelve un SSID desconocido.
        var manager = (WifiManager?)context.GetSystemService(Context.WifiService);
        if (manager is null || !manager.IsWifiEnabled)
            return null;

        return WifiSsidResolver.Normalize(manager.ConnectionInfo?.SSID);
#pragma warning restore CA1422
    }
}
