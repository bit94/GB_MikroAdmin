using System.Windows.Input;
using GB.MikroAdmin.Core.Models;
using GB.MikroAdmin.Core.Services;
using GB.MikroAdmin.Services;
using GB.MikroAdmin.Views;
using Microsoft.Maui.ApplicationModel;

namespace GB.MikroAdmin.ViewModels;

public sealed class LoginViewModel : ObservableObject
{
    private readonly IRouterSettingsStore _settings;
    private readonly IRouterService _router;
    private readonly ConnectionState _connection;
    private readonly TicketExpiryMonitor _monitor;
    private readonly IDiagnosticLog _diagnosticLog;
    private readonly IFileExporter _fileExporter;

    private string _host = "192.168.88.1";
    private string _port = "8729";
    private string _userName = "admin";
    private string _password = string.Empty;
    private string _message = string.Empty;
    private bool _simulated = true;
    private bool _useTls = true;
    private bool _isAdvancedOpen;
    private bool _isConnecting;
    private bool _isDiagnosing;
    private bool _isPasswordHidden = true;
    private string _diagnosticReport = string.Empty;
    private string _diagnosticLogPath = string.Empty;
    private string _trustedThumbprint = string.Empty;
    private string _diagnosedThumbprint = string.Empty;

    public LoginViewModel(
        IRouterSettingsStore settings,
        IRouterService router,
        ConnectionState connection,
        TicketExpiryMonitor monitor,
        IDiagnosticLog diagnosticLog,
        IFileExporter fileExporter)
    {
        _settings = settings;
        _router = router;
        _connection = connection;
        _monitor = monitor;
        _diagnosticLog = diagnosticLog;
        _fileExporter = fileExporter;
        ConnectCommand = new AsyncCommand(ConnectAsync);
        OpenGuideCommand = new AsyncCommand(() => Shell.Current.GoToAsync(Routes.Guide));
        DiagnoseCommand = new AsyncCommand(DiagnoseAsync);
        CopyDiagnosticCommand = new AsyncCommand(CopyDiagnosticAsync);
        ShareDiagnosticCommand = new AsyncCommand(ShareDiagnosticAsync);
        TrustDiagnosedCertificateCommand = new AsyncCommand(TrustDiagnosedCertificateAsync);
        ForgetCertificateCommand = new AsyncCommand(ForgetCertificateAsync);
        TogglePasswordCommand = new AsyncCommand(TogglePassword);
        ToggleAdvancedCommand = new AsyncCommand(() =>
        {
            IsAdvancedOpen = !IsAdvancedOpen;
            return Task.CompletedTask;
        });
    }

    public string AppVersion => $"Versión {AppInfo.Current.VersionString}";

    public string Host { get => _host; set => Set(ref _host, value); }
    public string Port { get => _port; set => Set(ref _port, value); }
    public string UserName { get => _userName; set => Set(ref _userName, value); }
    public string Password { get => _password; set => Set(ref _password, value); }

    public string Message
    {
        get => _message;
        set
        {
            if (Set(ref _message, value ?? string.Empty))
                Raise(nameof(HasMessage));
        }
    }

    public bool HasMessage => !string.IsNullOrWhiteSpace(_message);

    public bool Simulated
    {
        get => _simulated;
        set
        {
            if (Set(ref _simulated, value))
            {
                // El modo real siempre usa API-SSL/TLS; el simulado no necesita certificados.
                UseTls = !value;
                if (value)
                    IsAdvancedOpen = false;
                Raise(nameof(RequiresCredentials));
                Raise(nameof(ConnectButtonText));
            }
        }
    }

    public bool UseTls
    {
        get => _useTls;
        set => Set(ref _useTls, value);
    }

    /// <summary>En modo simulado no hace falta usuario ni contraseña reales.</summary>
    public bool RequiresCredentials => !Simulated;

    public string ConnectButtonText => Simulated ? "Entrar en modo simulado" : "Conectar";

    public bool IsAdvancedOpen
    {
        get => _isAdvancedOpen;
        set
        {
            if (Set(ref _isAdvancedOpen, value))
                Raise(nameof(AdvancedToggleText));
        }
    }

    public string AdvancedToggleText => IsAdvancedOpen ? "Ocultar opciones" : "Certificado y diagnóstico TLS";

    public bool IsPasswordHidden
    {
        get => _isPasswordHidden;
        set
        {
            if (Set(ref _isPasswordHidden, value))
                Raise(nameof(PasswordToggleText));
        }
    }

    public string PasswordToggleText => IsPasswordHidden ? "Mostrar" : "Ocultar";

    /// <summary>
    /// Huella SHA-256 del certificado del router en la que el usuario confía explícitamente.
    /// Vacía exige una CA de confianza; informada acepta solo ese certificado exacto.
    /// </summary>
    public string TrustedThumbprint
    {
        get => _trustedThumbprint;
        set
        {
            if (Set(ref _trustedThumbprint, value ?? string.Empty))
            {
                Raise(nameof(HasTrustedCertificate));
                Raise(nameof(CanTrustDiagnosedCertificate));
            }
        }
    }

    public bool HasTrustedCertificate => !string.IsNullOrWhiteSpace(_trustedThumbprint);

    public bool CanTrustDiagnosedCertificate
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_diagnosedThumbprint))
                return false;
            var pinned = RouterCertificatePolicy.NormalizeFingerprint(_trustedThumbprint);
            return !string.Equals(pinned, _diagnosedThumbprint, StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsConnecting
    {
        get => _isConnecting;
        private set => Set(ref _isConnecting, value);
    }

    public bool IsDiagnosing
    {
        get => _isDiagnosing;
        private set => Set(ref _isDiagnosing, value);
    }

    public string DiagnosticReport
    {
        get => _diagnosticReport;
        private set
        {
            if (Set(ref _diagnosticReport, value))
                Raise(nameof(HasDiagnosticReport));
        }
    }

    public bool HasDiagnosticReport => !string.IsNullOrWhiteSpace(_diagnosticReport);

    public string DiagnosticLogPath
    {
        get => _diagnosticLogPath;
        private set => Set(ref _diagnosticLogPath, value);
    }

    public ICommand ConnectCommand { get; }
    public ICommand OpenGuideCommand { get; }
    public ICommand DiagnoseCommand { get; }
    public ICommand CopyDiagnosticCommand { get; }
    public ICommand ShareDiagnosticCommand { get; }
    public ICommand TrustDiagnosedCertificateCommand { get; }
    public ICommand ForgetCertificateCommand { get; }
    public ICommand TogglePasswordCommand { get; }
    public ICommand ToggleAdvancedCommand { get; }

    public async Task RestoreAsync()
    {
        // Al volver a esta pantalla no debe quedar el error de la visita anterior; si la sesión
        // se perdió, se muestra el motivo que dejó ConnectionState.
        Message = _connection.ConsumeLoginMessage();
        try
        {
            var saved = await _settings.GetAsync();
            if (saved is null)
                return;

            // Si ya hay una contraseña escrita (por ejemplo, tras un intento fallido), no se
            // pisan los datos que el usuario está corrigiendo. Al volver tras desconectar el
            // campo está vacío y se recupera la configuración guardada.
            if (!string.IsNullOrEmpty(Password))
                return;

            Host = saved.Host;
            Port = saved.Port.ToString();
            UserName = saved.UserName;
            Simulated = saved.Simulated;
            UseTls = !saved.Simulated;
            TrustedThumbprint = saved.TrustedCertificateThumbprint ?? string.Empty;
            IsAdvancedOpen = false;
            IsPasswordHidden = true;

            // Se rellena para no pedirla en cada arranque. El campo está enmascarado y la copia
            // persistente sigue siendo la de SecureStorage; nunca se escribe en claro.
            Password = saved.Simulated ? string.Empty : saved.Password;
        }
        catch (Exception exception)
        {
            // Si el almacén seguro falla, se puede reintentar al volver a la pantalla.
            Message = $"No se pudo recuperar la conexión guardada: {exception.Message}";
            await _diagnosticLog.LogAsync("conexión", Message);
        }
    }

    private async Task ConnectAsync()
    {
        if (IsConnecting)
            return;

        IsConnecting = true;
        Message = string.Empty;
        try
        {
            if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
                throw new ArgumentException("El puerto debe estar entre 1 y 65535.");
            if (!Simulated && string.IsNullOrWhiteSpace(UserName))
                throw new ArgumentException("Indica el usuario del router.");

            // Se guarda antes de conectar para que el servicio lea la misma configuración.
            await _settings.SaveAsync(new RouterSettings(
                Host.Trim(), port, UserName.Trim(), Password,
                Simulated ? false : UseTls, Simulated,
                RouterCertificatePolicy.NormalizeFingerprint(TrustedThumbprint)));

            await _router.ConnectAsync();
            _connection.Refresh();
            _monitor.Start();

            await _diagnosticLog.LogAsync("conexión", $"Conectado a {Host.Trim()}:{port} (simulado={Simulated}).");
            Password = string.Empty;
            IsPasswordHidden = true;
            await Shell.Current.GoToAsync(Routes.Home);
        }
        catch (Exception exception)
        {
            Message = exception.Message;
            await _diagnosticLog.LogAsync("conexión", $"Fallo al conectar con {Host.Trim()}:{Port}: {exception.Message}");
            await TrySaveConnectionFailureAsync(exception);
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private async Task DiagnoseAsync()
    {
        if (IsDiagnosing)
            return;

        Message = string.Empty;
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
        {
            Message = "El puerto debe estar entre 1 y 65535.";
            return;
        }

        IsDiagnosing = true;
        DiagnosticReport = "Ejecutando diagnóstico TLS...";
        DiagnosticLogPath = string.Empty;
        _diagnosedThumbprint = string.Empty;
        Raise(nameof(CanTrustDiagnosedCertificate));
        try
        {
            var report = await RouterTlsDiagnostics.RunAsync(
                Host,
                port,
                TimeSpan.FromSeconds(8),
                RouterCertificatePolicy.NormalizeFingerprint(TrustedThumbprint));
            DiagnosticReport = report.ToText();
            _diagnosedThumbprint = report.CertificateSha256 ?? string.Empty;
            Raise(nameof(CanTrustDiagnosedCertificate));
            try
            {
                var path = await _diagnosticLog.SaveAsync("diagnostico-tls", DiagnosticReport);
                DiagnosticLogPath = $"Informe guardado en: {path}";
            }
            catch (Exception logException)
            {
                DiagnosticLogPath = $"No se pudo guardar el informe en disco: {logException.Message}";
            }

            await _diagnosticLog.LogAsync(
                "diagnóstico TLS",
                $"Resultado del diagnóstico para {Host.Trim()}:{port}: {report.Summary}");

            // En pantalla solo queda el aviso que exige actuar; el detalle está en el informe.
            Message = report.Succeeded
                ? string.Empty
                : report.CertificateReceived && !report.ExplicitlyTrusted
                    ? "El certificado del router no es de confianza. Si es tu router, pulsa «Confiar en este certificado»."
                    : "El diagnóstico TLS encontró un problema. Revisa el informe.";
        }
        catch (Exception exception)
        {
            DiagnosticReport = $"No se pudo completar el diagnóstico: {exception.Message}";
            await _diagnosticLog.LogAsync("diagnóstico TLS", $"Diagnóstico fallido: {exception.Message}");
        }
        finally
        {
            IsDiagnosing = false;
        }
    }

    private async Task TrustDiagnosedCertificateAsync()
    {
        if (string.IsNullOrWhiteSpace(_diagnosedThumbprint))
            return;

        TrustedThumbprint = _diagnosedThumbprint;
        Message = string.Empty;
        await _diagnosticLog.LogAsync("certificado", $"Certificado confiado por huella: {_diagnosedThumbprint}");
        await TryPersistSettingsAsync();
    }

    private async Task ForgetCertificateAsync()
    {
        TrustedThumbprint = string.Empty;
        Message = string.Empty;
        await _diagnosticLog.LogAsync("certificado", "Certificado confiado olvidado.");
        await TryPersistSettingsAsync();
    }

    private Task TogglePassword()
    {
        IsPasswordHidden = !IsPasswordHidden;
        return Task.CompletedTask;
    }

    private async Task TryPersistSettingsAsync()
    {
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
            return;

        try
        {
            await _settings.SaveAsync(new RouterSettings(
                Host.Trim(), port, UserName.Trim(), Password,
                Simulated ? false : UseTls, Simulated,
                RouterCertificatePolicy.NormalizeFingerprint(TrustedThumbprint)));
        }
        catch (Exception exception)
        {
            Message = $"No se pudo guardar la configuración: {exception.Message}";
            await _diagnosticLog.LogAsync("conexión", Message);
        }
    }

    private async Task CopyDiagnosticAsync()
    {
        if (!HasDiagnosticReport)
            return;

        await Clipboard.Default.SetTextAsync(DiagnosticReport);
        await _diagnosticLog.LogAsync("diagnóstico TLS", "Informe copiado al portapapeles.");
    }

    private async Task ShareDiagnosticAsync()
    {
        if (!HasDiagnosticReport)
            return;

        await _fileExporter.ShareTextAsync("diagnostico-tls.txt", DiagnosticReport, "Diagnóstico TLS");
    }

    private async Task TrySaveConnectionFailureAsync(Exception exception)
    {
        try
        {
            var text = $"Fecha: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n" +
                       $"Destino: {Host.Trim()}:{Port}\n" +
                       $"Error: {exception}\n";
            await _diagnosticLog.SaveAsync("conexion-fallida", text);
            await _diagnosticLog.LogAsync("conexión", $"Fallo guardado en conexion-fallida-ultimo.txt: {exception.GetType().Name}");
        }
        catch
        {
            // El registro es auxiliar: nunca debe tapar el error original de conexión.
        }
    }
}
