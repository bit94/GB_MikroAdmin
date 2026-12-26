using GB.MikroAdmin.Core.Services;
using GB.MikroAdmin.Services;
using Microsoft.Maui.ApplicationModel;

namespace GB.MikroAdmin.ViewModels;

/// <summary>
/// Base de los ViewModels de página: estado de carga y un único aviso visible. Los mensajes
/// rutinarios (éxitos, información, errores corregidos) se escriben en el registro de actividad;
/// en pantalla solo queda el error o aviso accionable de la última operación y se limpia al
/// iniciar otra o cambiar de pantalla.
/// </summary>
public abstract class PageViewModel : ObservableObject
{
    private readonly IDiagnosticLog _log;
    private bool _isBusy;
    private Notice? _notice;

    protected PageViewModel(ConnectionState connection, IDiagnosticLog log)
    {
        Connection = connection;
        _log = log;
    }

    public ConnectionState Connection { get; }

    public string AppVersion => $"Versión {AppInfo.Current.VersionString}";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
                Raise(nameof(IsIdle));
        }
    }

    public bool IsIdle => !_isBusy;

    public bool HasNotice => _notice is not null;
    public string NoticeText => _notice?.Text ?? string.Empty;
    public NoticeSeverity NoticeLevel => _notice?.Severity ?? NoticeSeverity.Info;

    /// <summary>Borra el aviso visible. Se llama al entrar en la página y al iniciar una acción.</summary>
    public void ClearNotice() => SetNotice(null);

    protected void Info(string text) => LogOnly(text, NoticeSeverity.Info);
    protected void Success(string text) => LogOnly(text, NoticeSeverity.Success);
    protected void Warn(string text) => Notify(text, NoticeSeverity.Warning);
    protected void Fail(string text) => Notify(text, NoticeSeverity.Error);

    protected Task LogAsync(string category, string message) => _log.LogAsync(category, message);

    /// <summary>
    /// Comprueba la sesión antes de una operación que necesita el router. Si no hay conexión,
    /// lleva al login en lugar de dejar la página mostrando un aviso que ya no se puede resolver.
    /// </summary>
    public async Task<bool> EnsureConnectedAsync()
    {
        if (Connection.IsConnected)
            return true;

        await Connection.HandleConnectionLostAsync();
        return false;
    }

    private void LogOnly(string text, NoticeSeverity severity)
        => _ = _log.LogAsync(severity.ToString(), text);

    private void Notify(string text, NoticeSeverity severity)
    {
        LogOnly(text, severity);
        SetNotice(new Notice(text, severity));
    }

    private void SetNotice(Notice? notice)
    {
        if (EqualityComparer<Notice?>.Default.Equals(_notice, notice))
            return;

        _notice = notice;
        Raise(nameof(HasNotice));
        Raise(nameof(NoticeText));
        Raise(nameof(NoticeLevel));
    }

    /// <summary>
    /// Ejecuta una operación de página controlando la carga y traduciendo el error a un aviso.
    /// Si <paramref name="clearNotice"/> es falso (refrescos automáticos) conserva el aviso actual.
    /// </summary>
    protected async Task RunAsync(Func<Task> action, bool clearNotice = true)
    {
        if (IsBusy)
            return;

        if (clearNotice)
            ClearNotice();

        IsBusy = true;
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            LogOnly("Operación cancelada.", NoticeSeverity.Warning);
        }
        catch (RouterConnectionException exception)
        {
            await Connection.HandleConnectionLostAsync(exception.Message);
        }
        catch (Exception exception)
        {
            Fail(exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
