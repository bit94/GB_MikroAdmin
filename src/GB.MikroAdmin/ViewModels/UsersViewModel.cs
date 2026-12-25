using System.Collections.ObjectModel;
using System.Windows.Input;
using GB.MikroAdmin.Core.Models;
using GB.MikroAdmin.Core.Services;
using GB.MikroAdmin.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace GB.MikroAdmin.ViewModels;

/// <summary>
/// Administración diaria de tickets: ver quién está conectado, cuánto tiempo lleva y cortar
/// a quien se pasó. La lista se refresca sola para no depender de pulsar "Actualizar".
/// </summary>
public sealed class UsersViewModel : PageViewModel
{
    private const string QuantityPreference = "batch.quantity";
    private const string ProfilePreference = "batch.profile";
    private const string SsidPreference = "batch.ssid";
    private const string PricePreference = "batch.price";

    private readonly IRouterService _router;
    private readonly IHotspotProvisioningService _provisioning;
    private readonly ITicketHistoryStore _history;
    private readonly IFileExporter _exporter;
    private readonly IWifiSsidProvider _wifiSsid;

    private string _filter = string.Empty;
    private string _batchQuantity = "10";
    private string _ticketBrand = string.Empty;
    private string _ticketSsid = string.Empty;
    private string _ticketPrice = string.Empty;
    private string _ticketStatusUrl = string.Empty;
    private HotspotProfile? _selectedProfile;
    private TicketExpiryModeOption? _selectedExpiryModeOption;
    private DateTime _specificExpiryDate = DateTime.Today.AddDays(1);
    private TimeSpan _specificExpiryTime = new(23, 59, 0);
    private TicketStateFilterOption? _selectedStateOption;
    private TicketProfileFilterOption? _selectedProfileOption;
    private TicketSortFilterOption? _selectedSortOption;
    private string _progressText = string.Empty;
    private double _progressPercent;
    private bool _isGenerating;
    private bool _isBatchDialogVisible;
    private CancellationTokenSource? _batchCancellation;
    private TicketBatchExport? _currentBatch;

    public UsersViewModel(
        IRouterService router,
        IHotspotProvisioningService provisioning,
        ITicketHistoryStore history,
        IFileExporter exporter,
        IWifiSsidProvider wifiSsid,
        ConnectionState connection,
        IDiagnosticLog log) : base(connection, log)
    {
        _router = router;
        _provisioning = provisioning;
        _history = history;
        _exporter = exporter;
        _wifiSsid = wifiSsid;

        // El formulario de generación se recuerda entre arranques: cantidad, red y precio.
        _batchQuantity = Preferences.Default.Get(QuantityPreference, "10");
        _ticketSsid = Preferences.Default.Get(SsidPreference, string.Empty);
        _ticketPrice = Preferences.Default.Get(PricePreference, string.Empty);

        StateOptions =
        [
            new("Todos los estados", null),
            new("En línea", TicketState.Online),
            new("Pausados", TicketState.Paused),
            new("Sin usar", TicketState.Available),
            new("Agotados", TicketState.Expired),
            new("Sin límite", TicketState.Unlimited)
        ];
        SortOptions =
        [
            new("Código (A–Z)", TicketSortOrder.NameAscending),
            new("Código (Z–A)", TicketSortOrder.NameDescending),
            new("Perfil (A–Z)", TicketSortOrder.ProfileAscending),
            new("Menos tiempo restante", TicketSortOrder.RemainingAscending),
            new("Más tiempo restante", TicketSortOrder.RemainingDescending),
            new("Estado", TicketSortOrder.State)
        ];
        ExpiryModeOptions =
        [
            new("Tiempo corrido", TicketExpiryMode.RunningTime,
                "El tiempo empieza a correr al generar el lote, aunque el cliente no se conecte."),
            new("Guardar tiempo", TicketExpiryMode.SavedTime,
                "Solo se descuenta mientras el cliente está conectado; se pausa al desconectarse."),
            new("Fecha específica", TicketExpiryMode.SpecificDate,
                "Los tickets dejan de funcionar en la fecha y hora indicadas.")
        ];
        _selectedExpiryModeOption = ExpiryModeOptions[0];
        _selectedStateOption = StateOptions[0];
        _selectedSortOption = SortOptions[0];

        ProfileOptions.Add(new("Todos los perfiles", null));
        _selectedProfileOption = ProfileOptions[0];

        RefreshCommand = new AsyncCommand(RefreshAsync);
        OpenBatchDialogCommand = new AsyncCommand(OpenBatchDialogAsync);
        CancelBatchDialogCommand = new AsyncCommand(() =>
        {
            IsBatchDialogVisible = false;
            ClearNotice();
            return Task.CompletedTask;
        });
        CreateBatchCommand = new AsyncCommand(CreateBatchAsync);
        CancelBatchCommand = new AsyncCommand(() => { _batchCancellation?.Cancel(); return Task.CompletedTask; });
        DeleteUserCommand = new AsyncCommand<HotspotUser>(DeleteUserAsync);
        RemoveExpiredCommand = new AsyncCommand(RemoveExpiredAsync);
        ClearGeneratedCommand = new AsyncCommand(() =>
        {
            Generated.Clear();
            _currentBatch = null;
            Raise(nameof(CanExport));
            Info("Lista de códigos generados vaciada.");
            return Task.CompletedTask;
        });
        ExportCsvCommand = new AsyncCommand(ExportCsvAsync);
        PrintCommand = new AsyncCommand(PrintAsync);
        ShareCommand = new AsyncCommand(ShareAsync);
        ShareHtmlCommand = new AsyncCommand(ShareHtmlAsync);
        CopyGeneratedCommand = new AsyncCommand<CreatedHotspotUser>(CopyGeneratedAsync);
        Generated.CollectionChanged += (_, _) => Raise(nameof(GeneratedCountText));
    }

    public ObservableCollection<HotspotUser> Users { get; } = [];

    public ObservableCollection<HotspotUser> FilteredUsers { get; } = [];

    public ObservableCollection<HotspotProfile> Profiles { get; } = [];

    public ObservableCollection<TicketProfileFilterOption> ProfileOptions { get; } = [];

    public IReadOnlyList<TicketStateFilterOption> StateOptions { get; }

    public IReadOnlyList<TicketSortFilterOption> SortOptions { get; }

    public IReadOnlyList<TicketExpiryModeOption> ExpiryModeOptions { get; }

    public ObservableCollection<CreatedHotspotUser> Generated { get; } = [];
    /// <summary>Texto de progreso mostrado durante la generación de un lote.</summary>
    public string ProgressText
    {
        get => _progressText;
        private set => Set(ref _progressText, value);
    }

    /// <summary>Avance de 0 a 100 para la barra de progreso.</summary>
    public double ProgressPercent
    {
        get => _progressPercent;
        private set => Set(ref _progressPercent, value);
    }

    /// <summary>Mientras se genera un lote se puede cancelar, y el botón de generar se bloquea.</summary>
    public bool IsGenerating
    {
        get => _isGenerating;
        private set
        {
            if (!Set(ref _isGenerating, value))
                return;

            Raise(nameof(CanExport));
            Raise(nameof(GenerateButtonText));
        }
    }

    /// <summary>El formulario de red y precio se pide en un modal antes de crear el lote.</summary>
    public bool IsBatchDialogVisible
    {
        get => _isBatchDialogVisible;
        private set => Set(ref _isBatchDialogVisible, value);
    }

    /// <summary>No hay nada que exportar hasta que exista un lote generado.</summary>
    public bool CanExport => Generated.Count > 0 && !IsGenerating;

    public string GeneratedCountText => Generated.Count == 1
        ? "1 código listo para entregar"
        : $"{Generated.Count} códigos listos para entregar";

    public string GenerateButtonText => IsGenerating ? "Generando…" : "Generar";

    public string Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) ApplyFilter(); }
    }

    public TicketStateFilterOption? SelectedStateOption
    {
        get => _selectedStateOption;
        set
        {
            if (value is null || Equals(_selectedStateOption, value))
                return;
            if (Set(ref _selectedStateOption, value))
                ApplyFilter();
        }
    }

    public TicketProfileFilterOption? SelectedProfileOption
    {
        get => _selectedProfileOption;
        set
        {
            if (value is null || Equals(_selectedProfileOption, value))
                return;
            if (Set(ref _selectedProfileOption, value))
                ApplyFilter();
        }
    }

    public TicketSortFilterOption? SelectedSortOption
    {
        get => _selectedSortOption;
        set
        {
            if (value is null || Equals(_selectedSortOption, value))
                return;
            if (Set(ref _selectedSortOption, value))
                ApplyFilter();
        }
    }

    public bool HasActiveFilter =>
        !string.IsNullOrWhiteSpace(Filter) ||
        SelectedStateOption?.State is not null ||
        SelectedProfileOption?.Profile is not null;

    public string FilteredCountText => $"{FilteredUsers.Count} de {Users.Count} tickets";

    public string BatchQuantity
    {
        get => _batchQuantity;
        set
        {
            if (Set(ref _batchQuantity, value))
                Preferences.Default.Set(QuantityPreference, value);
        }
    }

    /// <summary>Datos de la tarjeta; se piden antes de generar y viajan con el lote.</summary>
    public string TicketBrand { get => _ticketBrand; set => Set(ref _ticketBrand, value); }

    public string TicketSsid
    {
        get => _ticketSsid;
        set
        {
            if (Set(ref _ticketSsid, value))
                Preferences.Default.Set(SsidPreference, value);
        }
    }

    public string TicketPrice
    {
        get => _ticketPrice;
        set
        {
            if (Set(ref _ticketPrice, value))
                Preferences.Default.Set(PricePreference, value);
        }
    }

    public string TicketStatusUrl { get => _ticketStatusUrl; set => Set(ref _ticketStatusUrl, value); }

    /// <summary>Forma de contar el tiempo del lote; por defecto empieza a correr al generarlo.</summary>
    public TicketExpiryModeOption? SelectedExpiryModeOption
    {
        get => _selectedExpiryModeOption;
        set
        {
            if (value is null || Equals(_selectedExpiryModeOption, value))
                return;

            if (Set(ref _selectedExpiryModeOption, value))
            {
                Raise(nameof(IsSpecificExpiry));
                Raise(nameof(ExpiryModeHint));
            }
        }
    }

    public bool IsSpecificExpiry => SelectedExpiryModeOption?.Mode is TicketExpiryMode.SpecificDate;

    public string ExpiryModeHint => SelectedExpiryModeOption?.Hint ?? string.Empty;

    /// <summary>Fecha local elegida para el modo «Fecha específica».</summary>
    public DateTime SpecificExpiryDate
    {
        get => _specificExpiryDate;
        set => Set(ref _specificExpiryDate, value);
    }

    /// <summary>Hora local elegida para el modo «Fecha específica».</summary>
    public TimeSpan SpecificExpiryTime
    {
        get => _specificExpiryTime;
        set => Set(ref _specificExpiryTime, value);
    }

    public HotspotProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value))
                return;

            if (value is not null)
                Preferences.Default.Set(ProfilePreference, value.Name);
            Raise(nameof(SelectedProfileDurationText));
        }
    }

    /// <summary>Duración del perfil en lenguaje corriente, para revisarla antes de generar.</summary>
    public string SelectedProfileDurationText => SelectedProfile is not { } profile
        ? "Selecciona el perfil que usarán los tickets."
        : profile.TicketDuration is { } duration
            ? $"Duración por ticket: {TicketBatchExport.Humanize(duration)}."
            : "Este perfil no tiene duración configurada; no se pueden generar tickets.";

    public ICommand RefreshCommand { get; }
    public ICommand OpenBatchDialogCommand { get; }
    public ICommand CancelBatchDialogCommand { get; }
    public ICommand CreateBatchCommand { get; }
    public ICommand CancelBatchCommand { get; }
    public ICommand DeleteUserCommand { get; }
    public ICommand RemoveExpiredCommand { get; }
    public ICommand ClearGeneratedCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand ShareCommand { get; }
    public ICommand ShareHtmlCommand { get; }
    public ICommand CopyGeneratedCommand { get; }

    public Task RefreshAsync() => RunAsync(RefreshCoreAsync);

    /// <summary>Refresco automático cada 30 s: no borra ni pisa el aviso que el usuario esté leyendo.</summary>
    public Task RefreshSilentlyAsync()
        => RunAsync(RefreshCoreAsync, clearNotice: false);

    private async Task RefreshCoreAsync()
    {
        if (!await EnsureConnectedAsync())
            return;

        var users = await _router.GetUsersAsync();
        var profiles = await _router.GetProfilesAsync();

        Users.Clear();
        foreach (var user in users)
            Users.Add(user);

        Profiles.Clear();
        foreach (var profile in profiles)
            Profiles.Add(profile);

        UpdateProfileOptions();

        // En el primer refresco se recupera el perfil usado la última vez; después se mantiene
        // el que esté seleccionado aunque la lista se recargue.
        var preferredProfile = SelectedProfile?.Name ?? Preferences.Default.Get(ProfilePreference, string.Empty);
        SelectedProfile = Profiles.FirstOrDefault(p => p.Name == preferredProfile) ?? Profiles.FirstOrDefault();
        ApplyFilter();
        Connection.Refresh();
    }

    private void UpdateProfileOptions()
    {
        var selected = SelectedProfileOption?.Profile;
        var options = new List<TicketProfileFilterOption>
        {
            new("Todos los perfiles", null)
        };
        options.AddRange(Profiles.Select(profile => new TicketProfileFilterOption(profile.Name, profile.Name)));

        var chosen = options.FirstOrDefault(option =>
                         string.Equals(option.Profile, selected, StringComparison.OrdinalIgnoreCase))
                     ?? options[0];

        ProfileOptions.Clear();
        foreach (var option in options)
            ProfileOptions.Add(option);

        // Se actualiza el campo directamente para no aplicar el filtro antes de que termine el
        // refresco; se avisa siempre porque el selector pudo perder la selección al cambiar la lista.
        _selectedProfileOption = chosen;
        Raise(nameof(SelectedProfileOption));
    }

    /// <summary>
    /// Antes de pedir red y precio se valida lo elegido en la página: si falta el perfil o su
    /// duración, el modal no se abre y el aviso queda junto al formulario que hay que corregir.
    /// </summary>
    private async Task OpenBatchDialogAsync()
    {
        if (!await EnsureConnectedAsync())
            return;

        ClearNotice();
        try
        {
            ValidateBatchSetup();

            // Se propone la red a la que está conectado el dispositivo. Si Android no da el
            // SSID (sin permiso de ubicación o con la ubicación apagada) queda la última usada
            // o, en su defecto, el nombre de ejemplo.
            var detected = await _wifiSsid.GetCurrentSsidAsync();
            var resolved = WifiSsidResolver.Resolve(detected, TicketSsid);
            if (!string.Equals(TicketSsid, resolved, StringComparison.Ordinal))
                TicketSsid = resolved;

            IsBatchDialogVisible = true;
        }
        catch (Exception exception)
        {
            Fail(exception.Message);
        }
    }

    private (int Count, HotspotProfile Profile, TimeSpan Duration) ValidateBatchSetup()
    {
        if (!int.TryParse(BatchQuantity, out var count))
            throw new ArgumentException("La cantidad debe ser un número.");
        if (count is < HotspotProvisioningService.MinQuantity or > HotspotProvisioningService.MaxQuantity)
            throw new ArgumentException(
                $"La cantidad debe estar entre {HotspotProvisioningService.MinQuantity} y {HotspotProvisioningService.MaxQuantity}.");

        var profile = SelectedProfile
            ?? throw new ArgumentException("Selecciona el perfil que usarán los tickets.");
        var duration = profile.TicketDuration
            ?? throw new ArgumentException($"El perfil «{profile.Name}» no tiene duración de ticket. " +
                                           "Créalo de nuevo indicando la duración, o usa otro perfil.");

        return (count, profile, duration);
    }

    /// <summary>
    /// Un lote largo tarda minutos: se informa del avance y se permite cancelar. Lo ya creado
    /// se conserva, porque esos usuarios existen en el router aunque el lote se interrumpa.
    /// </summary>
    public async Task CreateBatchAsync()
    {
        if (IsGenerating)
            return;
        if (!await EnsureConnectedAsync())
            return;

        int count;
        HotspotProfile profile;
        TimeSpan duration;
        decimal price;
        string ssid;
        string? brand;
        string? statusUrl;
        DateTimeOffset createdAt;
        TicketExpiryMode expiryMode;
        DateTimeOffset? expiresAt;

        // Cada envío empieza sin el error del intento anterior: el modal muestra solo el
        // problema que hay que corregir ahora.
        ClearNotice();
        try
        {
            (count, profile, duration) = ValidateBatchSetup();

            // Todo lo que puede fallar por el formulario se valida antes de crear usuarios:
            // un precio mal escrito no debe dejar tickets huérfanos en el router.
            ssid = RequiredSsid();
            price = RequiredPrice();
            (expiryMode, expiresAt) = ResolveExpiry();
            brand = NullIfEmpty(TicketBrand);
            statusUrl = NullIfEmpty(TicketStatusUrl);
            createdAt = DateTimeOffset.Now;
        }
        catch (Exception exception)
        {
            Fail(exception.Message);
            return;
        }

        // Con los datos validados, el modal deja paso al progreso del lote.
        IsBatchDialogVisible = false;
        IsGenerating = true;
        try
        {
            Generated.Clear();
            _currentBatch = null;
            Raise(nameof(CanExport));
            ProgressPercent = 0;
            ProgressText = $"Preparando {count} tickets…";

            _batchCancellation?.Dispose();
            _batchCancellation = new CancellationTokenSource();

            // IProgress se construye en el hilo de interfaz; el servicio puede reportar desde
            // cualquier hilo y aquí se reencauza antes de tocar propiedades enlazadas.
            var progress = new Progress<BatchProgress>(report =>
            {
                ProgressPercent = report.Percent;
                ProgressText = $"{report.Completed} de {report.Total}…";
            });

            TicketBatchExport Snapshot(IReadOnlyList<CreatedHotspotUser> tickets) => new(
                createdAt, profile.Name, duration, tickets, brand, ssid, price, statusUrl);

            try
            {
                var created = await _provisioning.CreateBatchAsync(
                    count, profile.Name, duration, progress, _batchCancellation.Token, expiryMode, expiresAt);

                foreach (var ticket in created)
                    Generated.Add(ticket);

                _currentBatch = Snapshot(created);
                await _history.SaveAsync(_currentBatch);
                var expiryNote = expiryMode switch
                {
                    TicketExpiryMode.SavedTime =>
                        " El tiempo solo se descuenta mientras el cliente está conectado.",
                    TicketExpiryMode.SpecificDate when expiresAt is { } deadline =>
                        $" Vence el {deadline:dd/MM/yyyy HH:mm}.",
                    _ => " El tiempo corre desde ahora."
                };
                Success($"Se crearon {created.Count} tickets de {TicketBatchExport.Humanize(duration)}.{expiryNote} " +
                        "Puedes exportarlos o imprimirlos.");
            }
            catch (OperationCanceledException)
            {
                // Lo que ya se creó antes de cancelar sigue siendo válido: se guarda igual.
                await PersistGeneratedAsync(Snapshot);
                Warn($"Lote cancelado. Se conservaron {Generated.Count} tickets ya creados.");
            }
            catch (TicketBatchException partial)
            {
                foreach (var ticket in partial.Created)
                    Generated.Add(ticket);
                await PersistGeneratedAsync(Snapshot);
                Fail(partial.Message);
            }

            await LoadUsersAsync();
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
            IsGenerating = false;
            ProgressText = string.Empty;
            ProgressPercent = 0;
            Raise(nameof(CanExport));
        }
    }

    private Task CopyGeneratedAsync(CreatedHotspotUser? ticket) => RunAsync(async () =>
    {
        if (ticket is null)
            return;

        await Clipboard.Default.SetTextAsync(ticket.Name);
        Info($"Código {ticket.Name} copiado.");
    });

    private async Task PersistGeneratedAsync(Func<IReadOnlyList<CreatedHotspotUser>, TicketBatchExport> snapshot)
    {
        if (Generated.Count == 0)
            return;

        _currentBatch = snapshot([.. Generated]);
        await _history.SaveAsync(_currentBatch);
    }

    private (TicketExpiryMode Mode, DateTimeOffset? ExpiresAt) ResolveExpiry()
    {
        var option = SelectedExpiryModeOption ?? ExpiryModeOptions[0];
        if (option.Mode is not TicketExpiryMode.SpecificDate)
            return (option.Mode, null);

        var local = DateTime.SpecifyKind(SpecificExpiryDate.Date + SpecificExpiryTime, DateTimeKind.Local);
        var expiresAt = new DateTimeOffset(local);
        if (expiresAt <= DateTimeOffset.Now)
            throw new ArgumentException("La fecha y hora de vencimiento debe ser futura.");

        return (option.Mode, expiresAt);
    }

    /// <summary>La red y el precio se imprimen en cada tarjeta, así que ambos son obligatorios.</summary>
    private string RequiredSsid()
    {
        var ssid = TicketSsid.Trim();
        if (ssid.Length == 0)
            throw new ArgumentException("Indica la red Wi-Fi del ticket.");

        return ssid;
    }

    private decimal RequiredPrice()
    {
        var text = TicketPrice.Trim();
        if (text.Length == 0)
            throw new ArgumentException("Indica el precio del ticket.");

        if (!decimal.TryParse(text, out var parsed) || parsed < 0 || parsed > 100_000)
            throw new ArgumentException("El precio debe ser un número válido, por ejemplo 15.00.");

        return parsed;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private Task ExportCsvAsync() => RunAsync(async () =>
    {
        var batch = CurrentBatch();
        await _exporter.ShareTextAsync(
            $"tickets-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            TicketExporter.ToCsv(batch),
            "Exportar tickets a CSV");

        Success($"Se exportaron {batch.Tickets.Count} tickets a CSV.");
    });

    private Task PrintAsync() => RunAsync(async () =>
    {
        var batch = CurrentBatch();
        await _exporter.PrintAsync(
            $"tickets-{DateTime.Now:yyyyMMdd-HHmm}.pdf",
            TicketPdfWriter.WriteSheet(batch),
            $"Tickets {batch.Profile}");

        Success("PDF generado. Elige la impresora en la ventana que se abrió.");
    });

    private Task ShareAsync() => RunAsync(async () =>
    {
        var batch = CurrentBatch();
        await _exporter.ShareBytesAsync(
            $"tickets-{DateTime.Now:yyyyMMdd-HHmm}.pdf",
            TicketPdfWriter.WriteSheet(batch),
            "application/pdf",
            "Compartir tickets");

        Success("Listo para compartir.");
    });

    /// <summary>HTML autocontenido que el destinatario puede editar y reimprimir desde el navegador.</summary>
    private Task ShareHtmlAsync() => RunAsync(async () =>
    {
        var batch = CurrentBatch();
        await _exporter.ShareTextAsync(
            $"tickets-{DateTime.Now:yyyyMMdd-HHmm}.html",
            TicketHtmlWriter.ToHtml(batch),
            "Exportar tickets a HTML");

        Success($"Se exportaron {batch.Tickets.Count} tickets a HTML.");
    });

    /// <summary>
    /// Devuelve el lote congelado al generarlo. Antes se reconstruía con el perfil y los datos
    /// de la tarjeta que hubiera en pantalla, así que cambiar el selector después de generar
    /// alteraba el CSV y el PDF de un lote ya creado.
    /// </summary>
    private TicketBatchExport CurrentBatch()
    {
        if (_currentBatch is null || Generated.Count == 0)
            throw new InvalidOperationException("Genera un lote antes de exportarlo.");

        return _currentBatch;
    }

    private Task DeleteUserAsync(HotspotUser? user) => RunAsync(async () =>
    {
        if (user is null)
            return;

        if (await _router.RemoveUsersAsync([user.Name]) == 0)
            throw new InvalidOperationException($"El ticket «{user.Name}» ya no existe en el router.");

        Success($"Ticket «{user.Name}» eliminado.");
        await LoadUsersAsync();
    });

    private Task RemoveExpiredAsync() => RunAsync(async () =>
    {
        var expired = Users.Where(u => u.IsExpired).Select(u => u.Name).ToList();
        if (expired.Count == 0)
        {
            Info("No hay tickets agotados.");
            return;
        }

        var confirmed = await Shell.Current.DisplayAlertAsync(
            "Limpiar agotados",
            $"Se eliminarán {expired.Count} tickets agotados del router. Esta acción no se puede deshacer.",
            "Eliminar", "Cancelar");
        if (!confirmed)
            return;

        // Un único listado y un único borrado por lotes, por muchos que haya agotados.
        var removed = await _router.RemoveUsersAsync(expired);

        await LoadUsersAsync();
        Success(removed == expired.Count
            ? $"Se eliminaron {removed} tickets agotados."
            : $"Se eliminaron {removed} de {expired.Count}; el resto ya no existía en el router.");
    });

    private async Task LoadUsersAsync()
    {
        var users = await _router.GetUsersAsync();
        Users.Clear();
        foreach (var user in users)
            Users.Add(user);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var result = TicketListQuery.Apply(
            Users,
            new TicketListFilter(Filter, SelectedStateOption?.State, SelectedProfileOption?.Profile),
            SelectedSortOption?.Order ?? TicketSortOrder.NameAscending);

        FilteredUsers.Clear();
        foreach (var user in result)
            FilteredUsers.Add(user);

        Raise(nameof(Summary));
        Raise(nameof(HasActiveFilter));
        Raise(nameof(FilteredCountText));
    }

    /// <summary>Resumen en una línea, para leer el estado del router de un vistazo.</summary>
    public string Summary => Users.Count == 0
        ? "Sin tickets en el router."
        : $"{Users.Count} tickets · {Users.Count(u => u.State is TicketState.Online)} en línea · " +
          $"{Users.Count(u => u.State is TicketState.Paused)} pausados · " +
          $"{Users.Count(u => u.State is TicketState.Available)} sin usar · " +
          $"{Users.Count(u => u.State is TicketState.Expired)} agotados";
}

/// <summary>Opción visible en el selector de estado; null representa «todos».</summary>
public sealed record TicketStateFilterOption(string Label, TicketState? State);

/// <summary>Opción visible en el selector de perfil; null representa «todos».</summary>
public sealed record TicketProfileFilterOption(string Label, string? Profile);

/// <summary>Opción visible en el selector de orden de la lista.</summary>
public sealed record TicketSortFilterOption(string Label, TicketSortOrder Order);

/// <summary>Opción visible en el selector de forma de contar el tiempo del lote.</summary>
public sealed record TicketExpiryModeOption(string Label, TicketExpiryMode Mode, string Hint);
