using GB.MikroAdmin.Core.Models;

namespace GB.MikroAdmin.Core.Services;

/// <summary>
/// Conecta bajo demanda y delega en el transporte activo. Los métodos de escritura se exponen
/// de forma explícita para que la UI no dependa de la interfaz completa del transporte.
/// </summary>
/// <remarks>
/// Todas las operaciones pasan por un semáforo: una sesión de RouterOS atiende un comando a la
/// vez y la vigilancia de vencimientos consulta el router en paralelo con la pantalla de Tickets.
/// Sin esta serialización, dos listados simultáneos podían mezclar respuestas de la API.
/// Si el transporte pierde la sesión (por ejemplo, al cambiar de red Wi-Fi), se marca la sesión
/// como cerrada y se avisa con <see cref="ConnectionLost"/> para que la UI vuelva al login.
/// </remarks>
public sealed class RouterService : IRouterService, IRouterUserWriter
{
    private readonly IRouterSettingsStore _store;
    private readonly IRouterTransportFactory _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IRouterTransport? _transport;

    public RouterService(IRouterSettingsStore store, IRouterTransportFactory factory)
    {
        _store = store;
        _factory = factory;
    }

    public event EventHandler<string>? ConnectionLost;

    public bool IsConnected => _transport is not null;

    public string? ConnectedHost { get; private set; }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var settings = await _store.GetAsync()
                ?? throw new InvalidOperationException("Configura el router antes de conectar.");

            await DisposeTransportAsync();
            _transport = _factory.Create(settings.Simulated);
            try
            {
                await _transport.ConnectAsync(settings, cancellationToken);
            }
            catch
            {
                await DisposeTransportAsync();
                throw;
            }

            ConnectedHost = $"{settings.Host}:{settings.Port}{(settings.Simulated ? " (simulado)" : string.Empty)}";
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<IReadOnlyList<RouterInterface>> GetInterfacesAsync(CancellationToken cancellationToken = default)
        => ExecuteWithResultAsync(transport => transport.InterfacesAsync(cancellationToken), cancellationToken);

    public Task<IReadOnlyList<HotspotUser>> GetUsersAsync(CancellationToken cancellationToken = default)
        => ExecuteWithResultAsync(transport => transport.UsersAsync(cancellationToken), cancellationToken);

    public Task<IReadOnlyList<HotspotProfile>> GetProfilesAsync(CancellationToken cancellationToken = default)
        => ExecuteWithResultAsync(transport => transport.ProfilesAsync(cancellationToken), cancellationToken);

    public Task AddUserAsync(
        string name,
        string password,
        string profile,
        TimeSpan limit,
        CancellationToken cancellationToken = default,
        string? comment = null)
        => ExecuteAsync(transport => transport.AddUserAsync(name, password, profile, limit, cancellationToken, comment), cancellationToken);

    public Task ScheduleUserExpiryAsync(string batchId, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        => ExecuteAsync(transport => transport.ScheduleUserExpiryAsync(batchId, expiresAt, cancellationToken), cancellationToken);

    public Task AddProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken = default)
        => ExecuteAsync(transport => transport.AddProfileAsync(name, rateLimit, ticketDuration, cancellationToken), cancellationToken);

    public Task UpdateProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken = default)
        => ExecuteAsync(transport => transport.UpdateProfileAsync(name, rateLimit, ticketDuration, cancellationToken), cancellationToken);

    public Task<int> RemoveProfileAsync(string name, CancellationToken cancellationToken = default)
        => ExecuteWithResultAsync(transport => transport.RemoveProfileAsync(name, cancellationToken), cancellationToken);

    public Task<int> RemoveUsersAsync(IReadOnlyList<string> names, CancellationToken cancellationToken = default)
        => ExecuteWithResultAsync(transport => transport.RemoveUsersAsync(names, cancellationToken), cancellationToken);

    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await DisposeTransportAsync();
            ConnectedHost = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ExecuteAsync(Func<IRouterTransport, Task> operation, CancellationToken cancellationToken)
        => await ExecuteWithResultAsync(async transport =>
        {
            await operation(transport);
            return true;
        }, cancellationToken);

    private async Task<T> ExecuteWithResultAsync<T>(
        Func<IRouterTransport, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var lost = false;
        Exception? loss = null;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var transport = _transport
                ?? throw new RouterConnectionException("No hay conexión activa con el router. Vuelve a conectarte.");

            try
            {
                return await operation(transport);
            }
            catch (Exception exception) when (IsConnectionFailure(exception))
            {
                lost = true;
                loss = exception;
                await DisposeTransportAsync();
                ConnectedHost = null;
                throw new RouterConnectionException("Se perdió la conexión con el router. Vuelve a conectarte.", exception);
            }
        }
        finally
        {
            _gate.Release();
            if (lost)
                RaiseConnectionLost(loss?.Message ?? "Se perdió la conexión con el router.");
        }
    }

    private static bool IsConnectionFailure(Exception exception)
        => exception is RouterConnectionException
            or RouterWriteException { Kind: RouterWriteFailureKind.Connection }
            or IOException
            or System.Net.Sockets.SocketException
            or ObjectDisposedException;

    private void RaiseConnectionLost(string detail)
    {
        try
        {
            ConnectionLost?.Invoke(this, detail);
        }
        catch
        {
            // La notificación es auxiliar: nunca debe tapar el error original de la operación.
        }
    }

    private async ValueTask DisposeTransportAsync()
    {
        if (_transport is null)
            return;

        var transport = _transport;
        _transport = null;
        try
        {
            await transport.DisposeAsync();
        }
        catch
        {
            // El socket ya puede estar cerrado; liberar la referencia es lo importante.
        }
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}

public interface IRouterService : ITicketSource, IAsyncDisposable
{
    string? ConnectedHost { get; }
    event EventHandler<string>? ConnectionLost;
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RouterInterface>> GetInterfacesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HotspotProfile>> GetProfilesAsync(CancellationToken cancellationToken = default);
    Task AddUserAsync(string name, string password, string profile, TimeSpan limit, CancellationToken cancellationToken = default, string? comment = null);
    Task AddProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken = default);
    Task UpdateProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken = default);
    Task<int> RemoveProfileAsync(string name, CancellationToken cancellationToken = default);
    Task<int> RemoveUsersAsync(IReadOnlyList<string> names, CancellationToken cancellationToken = default);
    Task DisconnectAsync();
}

public sealed class RouterTransportFactory : IRouterTransportFactory
{
    private readonly Func<bool, IRouterTransport> _create;

    public RouterTransportFactory(Func<bool, IRouterTransport> create) => _create = create;

    public IRouterTransport Create(bool simulated) => _create(simulated);
}
