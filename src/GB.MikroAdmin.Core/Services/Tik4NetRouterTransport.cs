using GB.MikroAdmin.Core.Models;

namespace GB.MikroAdmin.Core.Services;

/// <summary>
/// Adaptador de tik4net. Todo el contacto con la API de RouterOS vive aquí para que ni los
/// ViewModels ni la UI conozcan sus comandos.
/// </summary>
public sealed class Tik4NetRouterTransport : IRouterTransport
{
    private ITikSession? _session;

    public Tik4NetRouterTransport(ITikSessionFactory sessionFactory)
    {
        SessionFactory = sessionFactory;
    }

    public ITikSessionFactory SessionFactory { get; }

    public async Task ConnectAsync(RouterSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.UserName))
            throw new ArgumentException("Host y usuario son obligatorios.");
        if (!settings.UseTls)
            throw new InvalidOperationException("El modo real exige API-SSL/TLS. Actívalo en el router y usa normalmente el puerto 8729.");

        await DisposeSessionAsync();

        // La validación del certificado vive en la fábrica, sobre el socket que abre tik4net.
        _session = await SessionFactory.OpenAsync(settings, cancellationToken);
    }

    public async Task<IReadOnlyList<RouterInterface>> InterfacesAsync(CancellationToken cancellationToken)
    {
        var rows = await Connected().ListAsync("/interface/print", cancellationToken);
        return rows.Select(r => new RouterInterface(
            r.GetString("name"),
            r.GetBool("running"),
            r.GetBool("disabled"),
            r.GetString("type"))).ToList();
    }

    public async Task<IReadOnlyList<HotspotUser>> UsersAsync(CancellationToken cancellationToken)
    {
        var session = Connected();
        var rows = await session.ListAsync("/ip/hotspot/user/print", cancellationToken);
        if (rows.Count == 0)
            return [];

        // El consumo vive en el usuario, pero "en línea" solo se sabe por las sesiones activas.
        var active = await session.ListAsync("/ip/hotspot/active/print", cancellationToken);
        var online = active
            .Select(r => r.GetStringOrNull("user"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return rows.Select(r =>
        {
            // Un limit-uptime ilegible lanza; es preferible a mostrar un ticket como ilimitado.
            var limit = RouterOsTime.Parse(r.GetString("limit-uptime"));
            var uptime = RouterOsTime.Parse(r.GetString("uptime")) ?? TimeSpan.Zero;
            var name = r.GetString("name");
            DateTimeOffset? expiresAt = TicketExpiryMarker.TryParse(r.GetStringOrNull("comment"), out var markerExpiry)
                ? markerExpiry
                : null;
            return new HotspotUser(
                name,
                r.GetStringOrNull("profile") ?? "default",
                limit,
                uptime,
                online.Contains(name),
                r.GetBool("disabled"),
                expiresAt);
        }).ToList();
    }

    public async Task<IReadOnlyList<HotspotProfile>> ProfilesAsync(CancellationToken cancellationToken)
    {
        var rows = await Connected().ListAsync("/ip/hotspot/user/profile/print", cancellationToken);
        return rows.Select(r => new HotspotProfile(
            r.GetString("name"),
            r.GetStringOrNull("rate-limit"),
            ReadTicketDuration(r),
            r.GetInt("shared-users", 1))).ToList();
    }

    /// <summary>
    /// La duración del ticket vive en <c>session-timeout</c>, que es el campo nativo del perfil en
    /// RouterOS. Se conserva la lectura del marcador antiguo en <c>comment</c> para perfiles ya
    /// creados, aunque RouterOS no admite ese campo al crear el perfil.
    /// </summary>
    private static TimeSpan? ReadTicketDuration(ITikRow row)
    {
        var sessionTimeout = row.GetStringOrNull("session-timeout");
        if (!string.IsNullOrWhiteSpace(sessionTimeout)
            && !string.Equals(sessionTimeout, "none", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var duration = RouterOsTime.Parse(sessionTimeout);
                if (duration > TimeSpan.Zero)
                    return duration;
            }
            catch (FormatException)
            {
                // Un valor raro no debe impedir listar los perfiles; se intenta el marcador antiguo.
            }
        }

        return ProfileMarker.ReadTicketDuration(row.GetStringOrNull("comment"));
    }

    public async Task AddUserAsync(
        string name,
        string password,
        string profile,
        TimeSpan limit,
        CancellationToken cancellationToken,
        string? comment = null)
    {
        var parameters = new Dictionary<string, string>
        {
            ["name"] = name,
            ["password"] = password,
            ["profile"] = profile,
            ["limit-uptime"] = RouterOsTime.ToRouterOs(limit)
        };
        if (!string.IsNullOrWhiteSpace(comment))
            parameters["comment"] = comment;

        await Connected().ExecuteAsync("/ip/hotspot/user/add", parameters, cancellationToken);
    }

    /// <summary>
    /// Programa una única ejecución del scheduler. La fecha y hora se interpretan en el reloj
    /// local del router, igual que las que muestra RouterOS.
    /// </summary>
    public async Task ScheduleUserExpiryAsync(string batchId, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var local = expiresAt.DateTime;
        await Connected().ExecuteAsync("/system/scheduler/add",
            new Dictionary<string, string>
            {
                ["name"] = RouterOsExpiryScript.SchedulerName(batchId),
                ["start-date"] = RouterOsExpiryScript.FormatDate(local),
                ["start-time"] = RouterOsExpiryScript.FormatTime(local),
                ["interval"] = "0s",
                ["on-event"] = RouterOsExpiryScript.BuildDisableScript(batchId)
            }, cancellationToken);
    }

    public async Task AddProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken)
        => await Connected().ExecuteAsync("/ip/hotspot/user/profile/add",
            new Dictionary<string, string>
            {
                ["name"] = name,
                ["rate-limit"] = rateLimit,
                ["shared-users"] = "1",
                ["session-timeout"] = RouterOsTime.ToRouterOs(ticketDuration)
            }, cancellationToken);

    /// <summary>
    /// Actualiza velocidad y duración sin tocar el nombre: los tickets existentes lo referencian.
    /// </summary>
    public async Task UpdateProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken)
    {
        var session = Connected();
        var row = await FindProfileAsync(session, name, cancellationToken)
            ?? throw new InvalidOperationException($"El perfil «{name}» ya no existe en el router.");

        await session.ExecuteAsync("/ip/hotspot/user/profile/set",
            new Dictionary<string, string>
            {
                ["numbers"] = row.GetString(".id"),
                ["rate-limit"] = rateLimit,
                ["session-timeout"] = RouterOsTime.ToRouterOs(ticketDuration)
            }, cancellationToken);
    }

    public async Task<int> RemoveProfileAsync(string name, CancellationToken cancellationToken)
    {
        var session = Connected();
        var row = await FindProfileAsync(session, name, cancellationToken);
        if (row is null)
            return 0;

        await session.ExecuteAsync("/ip/hotspot/user/profile/remove",
            new Dictionary<string, string> { ["numbers"] = row.GetString(".id") }, cancellationToken);
        return 1;
    }

    private static async Task<ITikRow?> FindProfileAsync(ITikSession session, string name, CancellationToken cancellationToken)
        => (await session.ListAsync("/ip/hotspot/user/profile/print", cancellationToken))
            .FirstOrDefault(r => string.Equals(r.GetStringOrNull("name"), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Elimina por <c>.id</c>, que es lo que acepta <c>numbers</c>: pasar nombres fallaba contra
    /// un equipo real. Se lista una sola vez y se borra todo en una llamada con
    /// <c>numbers=id1,id2,...</c>. Los nombres que ya no existen se ignoran: el estado deseado
    /// (que no estén) ya se cumple. Devuelve cuántos se borraron.
    /// </summary>
    public async Task<int> RemoveUsersAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        if (names.Count == 0)
            return 0;

        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var session = Connected();
        var ids = (await session.ListAsync("/ip/hotspot/user/print", cancellationToken))
            .Where(r => wanted.Contains(r.GetString("name")))
            .Select(r => r.GetString(".id"))
            .ToList();

        if (ids.Count == 0)
            return 0;

        await session.ExecuteAsync("/ip/hotspot/user/remove",
            new Dictionary<string, string> { ["numbers"] = string.Join(",", ids) }, cancellationToken);
        return ids.Count;
    }

    private ITikSession Connected()
        => _session ?? throw new RouterConnectionException("No hay conexión activa con el router.");

    private async ValueTask DisposeSessionAsync()
    {
        if (_session is null)
            return;
        await _session.DisposeAsync();
        _session = null;
    }

    public async ValueTask DisposeAsync() => await DisposeSessionAsync();
}

/// <summary>Fila de RouterOS con acceso tolerante a campos ausentes vistos como <c>dynamic</c>.</summary>
public interface ITikRow
{
    string GetString(string field);
    string? GetStringOrNull(string field);
    bool GetBool(string field);
    int GetInt(string field, int fallback);
}

public interface ITikSession : IAsyncDisposable
{
    Task<IReadOnlyList<ITikRow>> ListAsync(string command, CancellationToken cancellationToken);
    Task ExecuteAsync(string command, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken);
}

public interface ITikSessionFactory
{
    Task<ITikSession> OpenAsync(RouterSettings settings, CancellationToken cancellationToken);
}
