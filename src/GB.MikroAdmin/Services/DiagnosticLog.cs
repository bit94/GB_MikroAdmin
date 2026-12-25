using System.Text;

namespace GB.MikroAdmin.Services;

/// <summary>
/// Guarda los informes de diagnóstico y el registro de actividad en el almacén de datos de la app.
/// </summary>
public interface IDiagnosticLog
{
    /// <summary>Escribe el informe y devuelve la ruta del archivo creado.</summary>
    Task<string> SaveAsync(string prefix, string content);

    /// <summary>Añade una línea al registro diario de actividad (carpeta <c>logs</c>).</summary>
    Task LogAsync(string category, string message);
}

public sealed class MauiDiagnosticLog : IDiagnosticLog
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<string> SaveAsync(string prefix, string content)
    {
        var directory = LogDirectory();
        Directory.CreateDirectory(directory);

        var safePrefix = SafePart(prefix, "diagnostico");
        var path = Path.Combine(directory, $"{safePrefix}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        await File.WriteAllTextAsync(path, content);

        // Copia estable para que el último informe siempre esté en el mismo archivo.
        await File.WriteAllTextAsync(Path.Combine(directory, $"{safePrefix}-ultimo.txt"), content);
        return path;
    }

    public async Task LogAsync(string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] [{SafePart(category, "app")}] {message}{Environment.NewLine}";

        try
        {
            var directory = LogDirectory();
            var path = Path.Combine(directory, $"actividad-{DateTime.Now:yyyyMMdd}.log");

            await Gate.WaitAsync();
            try
            {
                Directory.CreateDirectory(directory);
                await File.AppendAllTextAsync(path, line, Encoding.UTF8);
            }
            finally
            {
                Gate.Release();
            }
        }
        catch
        {
            // El registro es auxiliar: un fallo de disco nunca debe interrumpir la interfaz.
        }
    }

    private static string LogDirectory() => Path.Combine(FileSystem.AppDataDirectory, "logs");

    private static string SafePart(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Trim().Select(c => invalid.Contains(c) ? '-' : c).ToArray());
        return cleaned.Length == 0 ? fallback : cleaned;
    }
}
