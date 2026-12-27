using System.Text;
using System.Text.Json;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;

namespace PrismForge.Core.Data;

public sealed record UserPreferences
{
    public const int DefaultExportQuality = 95;

    public bool GpuAccelerationEnabled { get; init; } = true;
    public bool TiledInferenceEnabled { get; init; } = true;
    public bool StripExifByDefault { get; init; } = true;
    public bool KeepSrgbByDefault { get; init; } = true;
    public ExportFormat LastExportFormat { get; init; } = ExportFormat.Jpeg;
    public int LastExportQuality { get; init; } = DefaultExportQuality;
    public string OutputFolder { get; init; } = "";
    public bool LocalLlmEnabled { get; init; } = false;
    public string LocalLlmEndpoint { get; init; } = "http://127.0.0.1:11434/v1/chat/completions";
    public string LocalLlmModel { get; init; } = "qwen2.5:1.5b";
}

public sealed class UserPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _filePath;

    public UserPreferencesStore(string filePath)
    {
        _filePath = filePath;
    }

    public UserPreferences Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_filePath))
                return new UserPreferences { OutputFolder = ExportManager.DefaultOutputFolder };

            try
            {
                var loaded = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(_filePath, Encoding.UTF8), JsonOpts);
                if (loaded is null)
                    return new UserPreferences { OutputFolder = ExportManager.DefaultOutputFolder };

                return loaded with
                {
                    LastExportQuality = Math.Clamp(loaded.LastExportQuality, 50, 100),
                    OutputFolder = string.IsNullOrWhiteSpace(loaded.OutputFolder)
                        ? ExportManager.DefaultOutputFolder
                        : loaded.OutputFolder
                };
            }
            catch
            {
                return new UserPreferences { OutputFolder = ExportManager.DefaultOutputFolder };
            }
        }
    }

    public void Save(UserPreferences prefs)
    {
        lock (_lock)
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var normalized = prefs with { LastExportQuality = Math.Clamp(prefs.LastExportQuality, 50, 100) };
            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(normalized, JsonOpts), Encoding.UTF8);
            File.Move(tmp, _filePath, overwrite: true);
        }
    }

    public static ExportFormat ParseExportFormat(string? raw) =>
        Enum.TryParse<ExportFormat>(raw, ignoreCase: true, out var format) ? format : ExportFormat.Jpeg;
}
