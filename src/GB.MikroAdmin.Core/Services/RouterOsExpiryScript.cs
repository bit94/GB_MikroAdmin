using System.Globalization;

namespace GB.MikroAdmin.Core.Services;

/// <summary>
/// Genera los datos que RouterOS 6 necesita para ejecutar una sola vez la desactivación de un
/// lote de tickets. RouterOS no trae fecha de vencimiento para usuarios de Hotspot, así que se
/// usa un scheduler con <c>interval=0s</c> que deshabilita los usuarios marcados y se borra a sí
/// mismo. La fecha de RouterOS 6 se escribe como <c>mmm/dd/yyyy</c> en minúsculas.
/// </summary>
public static class RouterOsExpiryScript
{
    public const string SchedulerPrefix = "gbexp-";

    public static string SchedulerName(string batchId)
    {
        ValidateBatchId(batchId);
        return $"{SchedulerPrefix}{batchId}";
    }

    /// <summary>Fecha de inicio en el formato de RouterOS 6 (por ejemplo <c>dec/25/2026</c>).</summary>
    public static string FormatDate(DateTime localExpiry)
        => localExpiry.ToString("MMM/dd/yyyy", CultureInfo.InvariantCulture).ToLowerInvariant();

    public static string FormatTime(DateTime localExpiry)
        => localExpiry.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// Deshabilita los usuarios cuyo comentario pertenece al lote, corta sus sesiones activas
    /// y elimina el scheduler. Se ejecuta en el reloj local del router.
    /// </summary>
    public static string BuildDisableScript(string batchId)
    {
        ValidateBatchId(batchId);
        var marker = $"{TicketExpiryMarker.Prefix}{batchId}:";
        var scheduler = SchedulerName(batchId);
        return
            $":foreach u in=[/ip hotspot user find where comment~\"{marker}\"] do={{ " +
            ":local n [/ip hotspot user get $u name]; " +
            "/ip hotspot user set numbers=$u disabled=yes; " +
            ":foreach a in=[/ip hotspot active find where user=$n] do={ /ip hotspot active remove numbers=$a } " +
            $"}}; /system scheduler remove [find where name=\"{scheduler}\"]";
    }

    private static void ValidateBatchId(string batchId)
    {
        if (string.IsNullOrWhiteSpace(batchId) || !batchId.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("El identificador del lote debe ser alfanumérico.", nameof(batchId));
    }
}
