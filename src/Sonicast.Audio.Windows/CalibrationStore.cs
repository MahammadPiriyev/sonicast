using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows;

/// <summary>
/// Stores explicit added playback delays and optional user-supplied absolute output latencies (labelled measured or
/// estimated); it never measures acoustic or transport delay itself.
/// </summary>
public sealed class CalibrationStore(string directory)
{
    /// <summary>Maximum supported delay, latency or uncertainty in milliseconds.</summary>
    public const double MaximumDelayMilliseconds = 1000;
    private const int Version = 1;
    private const int MaximumProfileBytes = 1024 * 1024;
    private static readonly TimeSpan MaximumAge = TimeSpan.FromDays(30);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Opens the shared calibration directory for this user.</summary>
    public static CalibrationStore ForCurrentUser()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(appData) || !Path.IsPathFullyQualified(appData))
        {
            throw new CalibrationException("The per-user LocalApplicationData directory is not available.");
        }

        return new CalibrationStore(Path.Combine(appData, "Sonicast", "calibration"));
    }

    /// <summary>Profile value for an output latency obtained through physical measurement.</summary>
    public const string EvidenceMeasured = "measured";
    /// <summary>Profile value for a user-supplied output latency estimate.</summary>
    public const string EvidenceEstimated = "estimated";

    /// <summary>Loads a named profile, or returns an empty profile when it has not been created.</summary>
    public CalibrationProfile Read(string name) => Guard(() => Load(ProfilePath(name)));

    /// <summary>Lists the names of stored profiles in sorted order.</summary>
    public IReadOnlyList<string> ListNames() => Guard<IReadOnlyList<string>>(() => Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory, "profile-*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path)["profile-".Length..])
            .Where(ValidName)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray()
        : []);

    /// <summary>Checks whether the latency evidence can be stored in a profile.</summary>
    public static bool ValidEvidence(string? kind) => kind is EvidenceMeasured or EvidenceEstimated;

    /// <summary>Stores or replaces one endpoint entry using its current format and transport.</summary>
    public void Set(
        string name,
        EndpointInfo endpoint,
        double delayMs,
        double? uncertaintyMs,
        DateTimeOffset now,
        double? outputLatencyMs = null,
        string? outputLatencyEvidence = null)
    {
        var format = endpoint.MixFormat ?? throw new CalibrationException("The endpoint must report its current mix format before calibration.");
        if (endpoint.State != EndpointState.Active)
        {
            throw new CalibrationException("Only an active endpoint can be calibrated.");
        }

        if (!ValidDelay(delayMs) || (uncertaintyMs is { } u && !ValidDelay(u)))
        {
            throw new CalibrationException("Delay and uncertainty must be between 0 and 1000 ms.");
        }

        if (outputLatencyMs is { } latency && !ValidDelay(latency))
        {
            throw new CalibrationException("Output latency must be between 0 and 1000 ms.");
        }

        if ((outputLatencyMs is null) != (outputLatencyEvidence is null) ||
            (outputLatencyEvidence is not null && !ValidEvidence(outputLatencyEvidence)))
        {
            throw new CalibrationException("Output latency needs an evidence kind of 'measured' or 'estimated'.");
        }

        var key = Key(endpoint.Id);
        var entry = new CalibrationEntry(delayMs, uncertaintyMs, now.ToUniversalTime(), format, endpoint.Transport,
            outputLatencyMs, outputLatencyEvidence);
        var path = ProfilePath(name);
        Guard(() =>
        {
            using var writeLock = AcquireWriteLock(path);
            var profile = Load(path);
            profile.Entries[key] = entry;
            Save(path, profile);
            return 0;
        });
    }

    /// <summary>Removes one endpoint entry, or the whole profile when no endpoint ID is supplied.</summary>
    public void Reset(string name, string? endpointId)
    {
        var path = ProfilePath(name);
        Guard(() =>
        {
            if (!Directory.Exists(directory))
            {
                return 0;
            }

            using var writeLock = AcquireWriteLock(path);
            if (endpointId is null)
            {
                File.Delete(path);
                return 0;
            }

            var profile = Load(path);
            if (!profile.Entries.Remove(Key(endpointId)))
            {
                return 0;
            }

            if (profile.Entries.Count == 0)
            {
                File.Delete(path);
            }
            else
            {
                Save(path, profile);
            }

            return 0;
        });
    }

    /// <summary>Maps file-system permission and I/O failures to a usage error instead of an internal error.</summary>
    private static T Guard<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (UnauthorizedAccessException)
        {
            throw new CalibrationException("The calibration profile storage is not accessible (permission denied). Check access to the per-user Sonicast calibration directory.");
        }
        catch (IOException)
        {
            throw new CalibrationException("The calibration profile could not be read or written (file system error). Retry, or reset the profile.");
        }
    }

    /// <summary>Validates a finite value against the profile's nonnegative millisecond range.</summary>
    public static bool ValidDelay(double value) => value is >= 0 and <= MaximumDelayMilliseconds;

    /// <summary>Hashes an opaque endpoint ID for storage without persisting the device name or full ID.</summary>
    public static string Key(string endpointId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpointId.ToUpperInvariant())));

    /// <summary>Returns why an entry is no longer applicable to this endpoint, or null when it still matches.</summary>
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
        if (!ValidName(name))
        {
            throw new CalibrationException("Profile name must be 1–40 ASCII letters, digits, hyphens or underscores.");
        }

        return Path.Combine(directory, "profile-" + name.ToLowerInvariant() + ".json");
    }

    private static bool ValidName(string name) => name.Length is >= 1 and <= 40 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// Exclusive advisory lock held for the duration of a write. The lock file is opened with DeleteOnClose, so it
    /// disappears when the last handle closes and no separate delete-after-close step can race with another writer.
    /// A writer that finds the file open (or delete-pending) reports contention after a few short retries.
    /// </summary>
    private FileStream AcquireWriteLock(string path)
    {
        Directory.CreateDirectory(directory);
        const int Attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    bufferSize: 1, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A delete-pending lock file reports access denied on Windows; a held one reports a sharing violation.
                if (attempt < Attempts)
                {
                    Thread.Sleep(20);
                    continue;
                }

                throw ex is IOException
                    ? new CalibrationException("The calibration profile is currently locked. Retry once the other operation ends.")
                    : new CalibrationException("The calibration profile could not be locked (permission denied or another operation is finishing). Retry.");
            }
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
                throw new CalibrationException("Calibration profile exceeds the supported size.");
            }

            var profile = JsonSerializer.Deserialize<CalibrationProfile>(stream, Json);
            if (profile is null || profile.Version != Version || profile.Entries is null ||
                profile.Entries.Any(pair => !ValidKey(pair.Key) || !ValidEntry(pair.Value)))
            {
                throw new CalibrationException("Calibration profile is invalid. Reset it or choose another profile.");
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
            throw new CalibrationException("Calibration profile is unreadable. Reset it or choose another profile.");
        }
    }

    private static bool ValidKey(string key) =>
        key.Length == 64 && key.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static bool ValidEntry(CalibrationEntry? entry) =>
        entry is not null && ValidDelay(entry.DelayMilliseconds) &&
        (entry.UncertaintyMilliseconds is not { } u || ValidDelay(u)) &&
        entry.CalibratedAtUtc != default && entry.MixFormat.SampleRate > 0 && entry.MixFormat.Channels > 0 &&
        Enum.IsDefined(entry.Transport) && ValidOutputLatency(entry);

    // Older profiles have neither field. Both must be present together; the evidence kind is never assumed.
    private static bool ValidOutputLatency(CalibrationEntry entry) =>
        (entry.OutputLatencyMilliseconds is null && entry.OutputLatencyEvidence is null) ||
        (entry.OutputLatencyMilliseconds is { } latency && ValidDelay(latency) && ValidEvidence(entry.OutputLatencyEvidence));

    private static void Save(string path, CalibrationProfile profile)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(profile, Json);
        if (bytes.Length > MaximumProfileBytes)
        {
            throw new CalibrationException("Calibration profile exceeds the supported size.");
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

/// <summary>A versioned calibration profile indexed by hashed endpoint ID.</summary>
public sealed record CalibrationProfile(int Version, Dictionary<string, CalibrationEntry> Entries);

/// <summary>A user-supplied delay and optional latency for one version of an endpoint configuration.</summary>
public sealed record CalibrationEntry(
    double DelayMilliseconds,
    double? UncertaintyMilliseconds,
    DateTimeOffset CalibratedAtUtc,
    AudioFormat MixFormat,
    EndpointTransport Transport,
    double? OutputLatencyMilliseconds = null,
    string? OutputLatencyEvidence = null);

/// <summary>Reports a calibration profile validation or storage error to either host.</summary>
public sealed class CalibrationException(string message) : Exception(message);
