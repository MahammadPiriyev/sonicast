using Sonicast.Audio.Windows;
using System.Globalization;
using Sonicast.Core.Endpoints;
using Sonicast.Core.Synchronization;

namespace Sonicast.Cli;

internal sealed record SyncCommandOptions(bool Enabled, IReadOnlyList<string> Delays, string? Profile, SyncMode Mode = SyncMode.Synchronized)
{
    public static SyncCommandOptions Parse(ParsedArgs args)
    {
        var sync = args.Has("sync");
        if (args.Values("sync").Count != 0)
        {
            throw new UsageException("--sync does not take a value.");
        }

        var delays = args.Values("delay");
        var profile = args.Single("profile");
        var hasDelay = args.Has("delay");
        var hasProfile = args.Has("profile");
        if ((hasDelay && delays.Count == 0) || (hasProfile && profile is null))
        {
            throw new UsageException("--delay and --profile require values when specified.");
        }

        if (!sync && (hasDelay || hasProfile))
        {
            throw new UsageException("--delay and --profile require --sync.");
        }

        var mode = ParseMode(args, sync);
        return new SyncCommandOptions(sync, delays, profile, mode);
    }

    /// <summary>Parses <c>--mode synchronized|low-latency|video</c>; it requires <c>--sync</c>.</summary>
    internal static SyncMode ParseMode(ParsedArgs args, bool sync)
    {
        var hasMode = args.Has("mode");
        var text = args.Single("mode");
        if (hasMode && text is null)
        {
            throw new UsageException("--mode requires a value: synchronized, low-latency or video.");
        }

        if (!hasMode)
        {
            return SyncMode.Synchronized;
        }

        if (!sync)
        {
            throw new UsageException("--mode requires --sync.");
        }

        return text!.ToLowerInvariant() switch
        {
            "synchronized" => SyncMode.Synchronized,
            "low-latency" => SyncMode.LowLatency,
            "video" => SyncMode.VideoSync,
            _ => throw new UsageException($"Unknown --mode '{text}'. Use synchronized, low-latency or video."),
        };
    }

    /// <summary>
    /// Absolute output latencies (beyond the OS stream) stored in the profile for valid, selected targets. Stale or
    /// changed entries are skipped here; <see cref="Resolve"/> already rejects them unless an explicit delay overrides.
    /// </summary>
    public IReadOnlyDictionary<string, double> ResolveOutputLatencies(
        IReadOnlyList<EndpointInfo> targets, CalibrationStore? store, DateTimeOffset now)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (Profile is not { } profileName || store is null)
        {
            return result;
        }

        var profile = store.Read(profileName);
        foreach (var endpoint in targets)
        {
            if (profile.Entries.TryGetValue(CalibrationStore.Key(endpoint.Id), out var entry) &&
                entry.OutputLatencyMilliseconds is { } latency &&
                CalibrationStore.InvalidReason(entry, endpoint, now) is null)
            {
                result[endpoint.Id] = latency;
            }
        }

        return result;
    }

    /// <summary>Endpoint IDs among <see cref="ResolveOutputLatencies"/> whose stored latency was measured.</summary>
    public IReadOnlySet<string> ResolveMeasuredOutputLatencyIds(
        IReadOnlyList<EndpointInfo> targets, CalibrationStore? store, DateTimeOffset now)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Profile is not { } profileName || store is null)
        {
            return result;
        }

        var profile = store.Read(profileName);
        foreach (var endpoint in targets)
        {
            if (profile.Entries.TryGetValue(CalibrationStore.Key(endpoint.Id), out var entry) &&
                entry.OutputLatencyMilliseconds is not null &&
                entry.OutputLatencyEvidence == CalibrationStore.EvidenceMeasured &&
                CalibrationStore.InvalidReason(entry, endpoint, now) is null)
            {
                result.Add(endpoint.Id);
            }
        }

        return result;
    }

    public IReadOnlyDictionary<string, double> Resolve(
        EndpointResolver resolver,
        IReadOnlyList<EndpointInfo> targets,
        CalibrationStore? store,
        DateTimeOffset now,
        Action<string> warn)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in Delays)
        {
            var separator = token.LastIndexOf('=');
            if (separator <= 0 || !double.TryParse(token[(separator + 1)..], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var delay) || !CalibrationStore.ValidDelay(delay))
            {
                throw new UsageException("--delay must look like <endpoint>=<0..1000 milliseconds>.");
            }

            if (!resolver.TryResolve(token[..separator], out var endpoint, out var error))
            {
                throw new UsageException(error);
            }

            if (!targets.Any(t => string.Equals(t.Id, endpoint.Id, StringComparison.OrdinalIgnoreCase)))
            {
                throw new UsageException("--delay refers to an endpoint that is not a managed target.");
            }

            if (!result.TryAdd(endpoint.Id, delay))
            {
                throw new UsageException("Specify --delay only once for each managed target.");
            }
        }

        if (Profile is { } profileName)
        {
            ArgumentNullException.ThrowIfNull(store);
            var profile = store.Read(profileName);
            if (profile.Entries.Count == 0)
            {
                throw new UsageException($"Calibration profile '{profileName}' has no entries.");
            }

            var matched = false;
            foreach (var endpoint in targets)
            {
                if (!profile.Entries.TryGetValue(CalibrationStore.Key(endpoint.Id), out var entry))
                {
                    if (!result.ContainsKey(endpoint.Id))
                    {
                        warn($"Profile '{profileName}' has no entry for {endpoint.FriendlyName}; using 0 ms added delay.");
                    }

                    continue;
                }

                matched = true;
                if (result.ContainsKey(endpoint.Id))
                {
                    continue; // Explicit values override stored observations, including stale entries.
                }

                if (CalibrationStore.InvalidReason(entry, endpoint, now) is { } reason)
                {
                    throw new UsageException($"Recalibrate {endpoint.FriendlyName}: {reason}. You can also specify an explicit --delay.");
                }

                result.Add(endpoint.Id, entry.DelayMilliseconds);
            }

            if (!matched)
            {
                throw new UsageException($"Calibration profile '{profileName}' does not match any selected endpoint.");
            }

            warn("Calibration is local and configuration-dependent. Recheck it after a reconnect or codec, volume processing, or routing change.");
        }

        return result;
    }
}
