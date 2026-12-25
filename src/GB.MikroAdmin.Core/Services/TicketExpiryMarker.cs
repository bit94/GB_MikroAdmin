using System.Globalization;

namespace GB.MikroAdmin.Core.Services;

/// <summary>
/// Marca que se guarda en el comentario del usuario de Hotspot para los lotes con vencimiento
/// por reloj. El comentario es visible y editable en RouterOS, pero no afecta al acceso: solo
/// sirve para que la app muestre el tiempo restante y para que el programador del router
/// deshabilite a los tickets del lote cuando vence.
/// </summary>
public static class TicketExpiryMarker
{
    public const string Prefix = "GBEXP:";

    public static string Format(string batchId, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return $"{Prefix}{batchId}:{expiresAt.ToUnixTimeSeconds()}";
    }

    public static bool TryParse(string? comment, out DateTimeOffset expiresAt)
        => TryParse(comment, out _, out expiresAt);

    public static bool TryParse(string? comment, out string batchId, out DateTimeOffset expiresAt)
    {
        batchId = string.Empty;
        expiresAt = default;
        if (string.IsNullOrWhiteSpace(comment))
            return false;

        var text = comment.Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        var rest = text[Prefix.Length..];
        var separator = rest.IndexOf(':');
        if (separator <= 0)
            return false;

        var id = rest[..separator];
        var secondsText = rest[(separator + 1)..];
        if (secondsText.Length == 0 || !secondsText.All(char.IsAsciiDigit))
            return false;
        if (!long.TryParse(secondsText, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return false;

        try
        {
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        batchId = id;
        return true;
    }

    public static bool MatchesBatch(string? comment, string batchId)
        => TryParse(comment, out var found, out _)
           && string.Equals(found, batchId, StringComparison.Ordinal);
}
