using GB.MikroAdmin.Core.Services;
using GB.MikroAdmin.Services;
using GB.MikroAdmin.Views;
using Microsoft.Maui.ApplicationModel;

namespace GB.MikroAdmin.ViewModels;

public enum NoticeSeverity { Info, Success, Warning, Error }

public sealed record Notice(string Text, NoticeSeverity Severity)
{
    public bool IsError => Severity is NoticeSeverity.Error;
}

/// <summary>
/// Estado de la sesión con el router, compartido por todas las páginas. Si el transporte pierde
/// la conexión (cambio de red, router inaccesible), se detiene la vigilancia, se cierra la sesión
/// y se vuelve al inicio de sesión con un mensaje claro.
/// </summary>
public sealed class ConnectionState : ObservableObject
{
    private readonly IRouterService _router;
    private readonly TicketExpiryMonitor _monitor;
    private readonly IDiagnosticLog _log;
    private readonly object _lossLock = new();
    private Task? _returning;
    private string _pendingLoginMessage = string.Empty;

    public ConnectionState(IRouterService router, TicketExpiryMonitor monitor, IDiagnosticLog log)
    {
        _router = router;
        _monitor = monitor;
        _log = log;
        _router.ConnectionLost += OnRouterConnectionLost;
    }

    public string? Host => _router.ConnectedHost;

    public bool IsConnected => _router.IsConnected;

    /// <summary>Descripción corta para la barra superior: "192.168.88.1:8729 (simulado)".</summary>
    public string Display => _router.ConnectedHost ?? "Sin conexión";

    public async Task DisconnectAsync()
    {
        await _router.DisconnectAsync();
        Refresh();
    }

    public void Refresh()
    {
        Raise(nameof(Host));
        Raise(nameof(IsConnected));
        Raise(nameof(Display));
    }

    /// <summary>Mensaje de una sola lectura que el login muestra tras perder la conexión.</summary>
    public string ConsumeLoginMessage()
    {
        var message = _pendingLoginMessage;
        _pendingLoginMessage = string.Empty;
        return message;
    }

    /// <summary>
    /// Vuelve al login una sola vez aunque lo pidan a la vez la pantalla y la vigilancia.
    /// </summary>
    public Task HandleConnectionLostAsync(string? detail = null)
    {
        lock (_lossLock)
        {
            if (_returning is { IsCompleted: false })
                return _returning;

            _returning = MainThread.InvokeOnMainThreadAsync(() => ReturnToLoginAsync(detail));
            return _returning;
        }
    }

    private void OnRouterConnectionLost(object? sender, string detail)
        => _ = HandleConnectionLostAsync(detail);

    private async Task ReturnToLoginAsync(string? detail)
    {
        try
        {
            var wasConnected = _router.IsConnected;
            // El evento ConnectionLost llega cuando RouterService ya cerró el transporte; el
            // detalle es lo que distingue una pérdida real de una operación sin sesión.
            var lost = wasConnected || !string.IsNullOrWhiteSpace(detail);
            await _monitor.StopAsync();

            if (wasConnected)
                await _router.DisconnectAsync();

            _pendingLoginMessage = lost
                ? "Se perdió la conexión con el router. Vuelve a conectarte."
                : "No hay conexión activa con el router. Vuelve a conectarte.";

            Refresh();

            await _log.LogAsync("sesión", lost
                ? $"Conexión perdida; se vuelve al inicio de sesión. {detail}".Trim()
                : "Sin conexión activa; se vuelve al inicio de sesión.");

            if (Shell.Current is { } shell)
                await shell.GoToAsync(Routes.LoginRoot);
        }
        catch (Exception exception)
        {
            await _log.LogAsync("sesión", $"No se pudo volver al inicio de sesión: {exception.Message}");
        }
    }
}
