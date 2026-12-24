using System.Text.Json;
using System.Text.Json.Serialization;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Cross-platform, atomic, per-file-locked JSON settings store dedicated to Octelyo.
/// Does not touch OctetLedger's settings or Windows mutex namespace.
/// </summary>
public sealed class OctelyoSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string settingsPath;
    private readonly string lockPath;

    public OctelyoSettingsStore(string settingsPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        this.settingsPath = Path.GetFullPath(settingsPath);
        lockPath = this.settingsPath + ".lock";
    }

    public string SettingsPath => settingsPath;

    public AppSettings Load()
    {
        if (!File.Exists(settingsPath))
        {
            return new AppSettings();
        }

        var json = File.ReadAllText(settingsPath);
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
                   ?? throw new InvalidDataException($"Settings file '{settingsPath}' is empty or null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Settings file '{settingsPath}' contains invalid JSON.", ex);
        }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        var directory = Path.GetDirectoryName(settingsPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var fileLock = AcquireLock();
        var updated = transform(Load());
        WriteAtomic(updated);
        return updated;
    }

    private FileStream AcquireLock()
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.DeleteOnClose);
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }

    private void WriteAtomic(AppSettings settings)
    {
        var tempPath = $"{settingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));
            for (var attempt = 1; attempt <= 10; attempt++)
            {
                try
                {
                    File.Move(tempPath, settingsPath, overwrite: true);
                    return;
                }
                catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(20 * attempt);
                }
            }
            File.Move(tempPath, settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (IOException) { }
            }
        }
    }
}
