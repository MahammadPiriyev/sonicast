using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;

namespace Sonicast.Cli;

/// <summary>Stores explicit added playback delays; it does not estimate acoustic or transport delay.</summary>
internal sealed class CalibrationStore(string directory)
{
    public const double MaximumDelayMilliseconds = 1000;
    private const int Version = 1;
    private const int MaximumProfileBytes = 1024 * 1024;
    private static readonly TimeSpan MaximumAge = TimeSpan.FromDays(30);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static CalibrationStore ForCurrentUser()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(appData) || !Path.IsPathFullyQualified(appData))
        {
            throw new UsageException("The per-user LocalApplicationData directory is not available.");
        }

        return new CalibrationStore(Path.Combine(appData, "Sonicast", "calibration"));
    }

    public CalibrationProfile Read(string name) => Load(ProfilePath(name));

    public void Set(string name, EndpointInfo endpoint, double delayMs, double? uncertaintyMs, DateTimeOffset now)
    {
        var format = endpoint.MixFormat ?? throw new UsageException("The endpoint must report its current mix format before calibration.");
        if (endpoint.State != EndpointState.Active)
        {
            throw new UsageException("Only an active endpoint can be calibrated.");
        }

        if (!ValidDelay(delayMs) || (uncertaintyMs is { } u && !ValidDelay(u)))
        {
            throw new UsageException("Delay and uncertainty must be between 0 and 1000 ms.");
        }

        var key = Key(endpoint.Id);
        var entry = new CalibrationEntry(delayMs, uncertaintyMs, now.ToUniversalTime(), format, endpoint.Transport);
        var path = ProfilePath(name);
        using var writeLock = AcquireWriteLock(path);
        var profile = Load(path);
        profile.Entries[key] = entry;
        Save(path, profile);
    }

    public void Reset(string name, string? endpointId)
    {
        var path = ProfilePath(name);
        if (!Directory.Exists(directory))
        {
            return;
        }

        using var writeLock = AcquireWriteLock(path);
        if (endpointId is null)
        {
            File.Delete(path);
            return;
        }

        var profile = Load(path);
        if (!profile.Entries.Remove(Key(endpointId)))
        {
            return;
        }

        if (profile.Entries.Count == 0)
        {
            File.Delete(path);
        }
        else
        {
            Save(path, profile);
        }
    }

    public static bool ValidDelay(double value) => value is >= 0 and <= MaximumDelayMilliseconds;

    // Opaque exact ID is stable within an endpoint installation. Avoid persisting device names or full IDs.
    public static string Key(string endpointId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpointId.ToUpperInvariant())));

    public static string? InvalidReason(CalibrationEntry entry, EndpointInfo endpoint, DateTimeOffset now)
    {
        if (endpoint.State != EndpointState.Active)
        {
            return "endpoint is inactive";
        }

        if (endpoint.MixFormat != entry.MixFormat || endpoint.Transport != entry.Transport)
        {
            return "mix format or reported transport changed";
        }

        if (entry.CalibratedAtUtc > now.AddMinutes(5) || now - entry.CalibratedAtUtc > MaximumAge)
        {
            return "the calibration timestamp is in the future or older than 30 days";
        }

        return null;
    }

    private string ProfilePath(string name)
    {
        if (name.Length is < 1 or > 40 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
        {
            throw new UsageException("Profile name must be 1–40 ASCII letters, digits, hyphens or underscores.");
        }

        return Path.Combine(directory, "profile-" + name.ToLowerInvariant() + ".json");
    }

    private FileStream AcquireWriteLock(string path)
    {
        Directory.CreateDirectory(directory);
        try
        {
            return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new UsageException("The calibration profile is currently locked. Retry once the other operation ends.");
        }
    }

    private static CalibrationProfile Load(string path)
    {
        try
        {
            // Allow atomic replacement by another invocation while this handle is open.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaximumProfileBytes)
            {
                throw new UsageException("Calibration profile exceeds the supported size.");
            }

            var profile = JsonSerializer.Deserialize<CalibrationProfile>(stream, Json);
            if (profile is null || profile.Version != Version || profile.Entries is null ||
                profile.Entries.Any(pair => !ValidKey(pair.Key) || !ValidEntry(pair.Value)))
            {
                throw new UsageException("Calibration profile is invalid. Reset it or choose another profile.");
            }

            return profile;
        }
        catch (FileNotFoundException)
        {
            return new CalibrationProfile(Version, []);
        }
        catch (DirectoryNotFoundException)
        {
            return new CalibrationProfile(Version, []);
        }
        catch (JsonException)
        {
            throw new UsageException("Calibration profile is unreadable. Reset it or choose another profile.");
        }
    }

    private static bool ValidKey(string key) =>
        key.Length == 64 && key.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static bool ValidEntry(CalibrationEntry? entry) =>
        entry is not null && ValidDelay(entry.DelayMilliseconds) &&
        (entry.UncertaintyMilliseconds is not { } u || ValidDelay(u)) &&
        entry.CalibratedAtUtc != default && entry.MixFormat.SampleRate > 0 && entry.MixFormat.Channels > 0 &&
        Enum.IsDefined(entry.Transport);

    private static void Save(string path, CalibrationProfile profile)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(profile, Json);
        if (bytes.Length > MaximumProfileBytes)
        {
            throw new UsageException("Calibration profile exceeds the supported size.");
        }

        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}

internal sealed record CalibrationProfile(int Version, Dictionary<string, CalibrationEntry> Entries);

internal sealed record CalibrationEntry(
    double DelayMilliseconds,
    double? UncertaintyMilliseconds,
    DateTimeOffset CalibratedAtUtc,
    AudioFormat MixFormat,
    EndpointTransport Transport);
