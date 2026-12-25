using System;

namespace GB.MikroAdmin.Core.Services;

/// <summary>
/// Decide qué red Wi-Fi se propone en el formulario del ticket: la que detecta el dispositivo,
/// la última guardada o, si no hay ninguna, el nombre de ejemplo de la instalación.
/// </summary>
public static class WifiSsidResolver
{
    private const string SuffixToRemove = "_PA01";

    /// <summary>Red de ejemplo que se usa cuando el dispositivo no puede informar del SSID actual.</summary>
    public const string DefaultSsid = "GB_nextGen";

    /// <summary>
    /// Normaliza el valor que devuelve el sistema. Android suele entregar el SSID entre
    /// comillas y, sin permiso de ubicación, devuelve literales como <c>&lt;unknown ssid&gt;</c>.
    /// También quita el sufijo <c>_PA01</c> del SSID.
    /// </summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var value = raw.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            value = value[1..^1].Trim();

        if (value.Length == 0
            || value.Contains("unknown ssid", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "0x", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (value.EndsWith(SuffixToRemove, StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^SuffixToRemove.Length].TrimEnd();
            if (value.Length == 0)
                return null;
        }

        return value;
    }

    /// <summary>
    /// Prioriza el SSID detectado; si no se pudo leer, conserva el que ya estaba escrito y, por
    /// último, usa <see cref="DefaultSsid"/> para que el campo nunca quede vacío.
    /// </summary>
    public static string Resolve(string? detected, string? current = null)
        => Normalize(detected) ?? Normalize(current) ?? DefaultSsid;
}
