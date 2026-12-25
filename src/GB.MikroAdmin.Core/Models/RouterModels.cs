namespace GB.MikroAdmin.Core.Models;

/// <summary>
/// Configuración de conexión. <see cref="TrustedCertificateThumbprint"/> es la huella SHA-256
/// (hexadecimal) de un certificado del router en el que el usuario confía explícitamente; si se
/// indica, se acepta ese certificado aunque sea autofirmado. Vacío o nulo exige CA de confianza.
/// </summary>
public record RouterSettings(
    string Host,
    int Port,
    string UserName,
    string Password,
    bool UseTls,
    bool Simulated,
    string? TrustedCertificateThumbprint = null);

public record RouterInterface(string Name, bool Running, bool Disabled, string Type);

/// <summary>Estado de consumo de un ticket, derivado del tiempo consumido y de si tiene sesión activa.</summary>
public enum TicketState
{
    /// <summary>Sin límite de tiempo configurado: el consumo no determina su estado.</summary>
    Unlimited,
    /// <summary>Aún no consumido y con tiempo restante.</summary>
    Available,
    /// <summary>Tiene una sesión activa en este momento.</summary>
    Online,
    /// <summary>Ya consumió tiempo y no tiene sesión activa: el contador está en pausa.</summary>
    Paused,
    /// <summary>Agotó su tiempo, pero el equipo aún lo conserva.</summary>
    Expired
}

/// <summary>Cómo se cuenta el tiempo de un lote de tickets al crearlo.</summary>
public enum TicketExpiryMode
{
    /// <summary>El reloj corre desde la creación del lote aunque el cliente no esté conectado.</summary>
    RunningTime,
    /// <summary>El tiempo solo se descuenta mientras el ticket tiene sesión activa.</summary>
    SavedTime,
    /// <summary>Los tickets dejan de ser válidos en una fecha y hora concretas.</summary>
    SpecificDate
}

public record HotspotUser(
    string Name,
    string Profile,
    TimeSpan? LimitUptime,
    TimeSpan Uptime,
    bool IsOnline,
    bool IsDisabled = false,
    DateTimeOffset? ExpiresAt = null)
{
    public bool IsExpired
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return IsDisabled
                || (LimitUptime is { } limit && Uptime >= limit)
                || (ExpiresAt is { } expires && now >= expires);
        }
    }

    public TimeSpan? Remaining
    {
        get
        {
            if (LimitUptime is null && ExpiresAt is null)
                return null;
            if (IsExpired)
                return TimeSpan.Zero;

            var now = DateTimeOffset.UtcNow;
            TimeSpan? byLimit = LimitUptime is { } limit
                ? (limit > Uptime ? limit - Uptime : TimeSpan.Zero)
                : null;
            TimeSpan? byClock = ExpiresAt is { } expires
                ? (expires > now ? expires - now : TimeSpan.Zero)
                : null;

            if (byLimit is null)
                return byClock;
            if (byClock is null)
                return byLimit;
            return byLimit < byClock ? byLimit : byClock;
        }
    }

    /// <summary>Porcentaje consumido de 0 a 100; 0 cuando no hay límite.</summary>
    public double ConsumedPercent => LimitUptime is { Ticks: > 0 } limit
        ? Math.Clamp(Uptime.TotalMilliseconds / limit.TotalMilliseconds * 100, 0, 100)
        : 0;

    public TicketState State => IsExpired
        ? TicketState.Expired
        : LimitUptime is null && ExpiresAt is null ? TicketState.Unlimited
        : IsOnline ? TicketState.Online
        : Uptime > TimeSpan.Zero ? TicketState.Paused
        : TicketState.Available;
}

public record HotspotProfile(
    string Name,
    string? RateLimit,
    TimeSpan? TicketDuration,
    int SharedUsers);
