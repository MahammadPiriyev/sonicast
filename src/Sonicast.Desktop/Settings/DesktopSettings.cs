using System.Text.Json;
using Sonicast.Core.Synchronization;

namespace Sonicast.Desktop.Settings;

internal enum Appearance
{
    System,
    Light,
    Dark,
}

internal sealed record WindowPlacement(double Width = 1080, double Height = 765,
    int? X = null, int? Y = null, bool Maximized = false);

internal sealed record OutputPreference(bool Selected = false, double Volume = 100, double? Delay = null, string? Name = null);

internal sealed record DesktopSettings
{
    public int Version { get; init; } = 1;
    public Appearance Appearance { get; init; }
    public bool Synchronize { get; init; } = true;
    public SyncMode Mode { get; init; } = SyncMode.Synchronized;
    public double BufferMilliseconds { get; init; } = 60;
    public double MasterVolume { get; init; } = 20;
    public bool CloseToTray { get; init; }
    public bool AutoReconnect { get; init; } = true;
    public string? ActiveProfile { get; init; }
    public WindowPlacement Window { get; init; } = new();
    public Dictionary<string, OutputPreference> Outputs { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public (DesktopSettings Settings, string? Warning) Load()
    {
        try
        {
            using var stream = File.OpenRead(path);
            var settings = stream.Length <= 1024 * 1024 ? JsonSerializer.Deserialize<DesktopSettings>(stream, Json) : null;
            if (settings is null || settings.Version != 1 || settings.Outputs is null || settings.Window is null ||
                !Enum.IsDefined(settings.Appearance) || !Enum.IsDefined(settings.Mode) ||
                settings.MasterVolume is not (>= 0 and <= 100) || settings.BufferMilliseconds is not (>= 20 and <= 1000) ||
                settings.Window.Width is not (>= 640 and <= 10000) || settings.Window.Height is not (>= 510 and <= 10000) ||
                settings.Outputs.Values.Any(output => output is null || output.Volume is not (>= 0 and <= 100) ||
                    output.Delay is not (null or (>= 0 and <= 1000))))
            {
                return (new DesktopSettings(), "Desktop preferences are invalid. Defaults were loaded.");
            }

            return (settings with { Outputs = new(settings.Outputs, StringComparer.OrdinalIgnoreCase) }, null);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return (new DesktopSettings(), null);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (new DesktopSettings(), "Desktop preferences could not be loaded. Defaults were restored.");
        }
    }

    public void Save(DesktopSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, Json);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
