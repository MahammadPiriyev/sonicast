using System.Globalization;
using Sonicast.Audio.Windows;
using Sonicast.Core.Endpoints;

namespace Sonicast.Cli.Commands;

internal static class CalibrateCommand
{
    public static int Run(ParsedArgs args, WindowsAudioBackend backend) =>
        Run(args, () => new EndpointResolver(backend.Endpoints), CalibrationStore.ForCurrentUser(), DateTimeOffset.UtcNow);

    internal static int Run(ParsedArgs args, Func<EndpointResolver> resolve, CalibrationStore store, DateTimeOffset now)
    {
        if (args.Positionals.Count != 1)
        {
            throw new UsageException("Use 'calibrate set', 'calibrate list', or 'calibrate reset'.");
        }

        var verb = args.Positionals[0].ToLowerInvariant();
        var profile = args.Single("profile") ?? throw new UsageException("--profile requires a profile name.");
        switch (verb)
        {
            case "set":
            {
                var endpoint = args.Single("endpoint") ?? throw new UsageException("--endpoint is required.");
                var delay = args.Number("delay-ms", 0, CalibrationStore.MaximumDelayMilliseconds) ??
                    throw new UsageException("--delay-ms is required.");
                var uncertainty = args.Number("uncertainty-ms", 0, CalibrationStore.MaximumDelayMilliseconds);
                args.RejectUnknownOptions();
                var device = Find(resolve(), endpoint);
                store.Set(profile, device, delay, uncertainty, now);
                Console.WriteLine($"Saved {FormatMs(delay)} added delay in profile '{profile}' for {device.FriendlyName}.");
                Console.WriteLine("This is manual compensation, not measured acoustic synchronization.");
                break;
            }

            case "list":
            {
                var json = args.Has("json");
                args.RejectUnknownOptions();
                var entries = store.Read(profile).Entries;
                if (json)
                {
                    Output.WriteJson(new
                    {
                        profile,
                        entries = entries.Select(p => new { endpointKey = p.Key, calibration = p.Value }),
                    });
                }
                else if (entries.Count == 0)
                {
                    Console.WriteLine($"Profile '{profile}' has no calibration entries.");
                }
                else
                {
                    foreach (var (key, entry) in entries)
                    {
                        var uncertainty = entry.UncertaintyMilliseconds is { } u ? FormatMs(u) : "unknown";
                        Console.WriteLine($"{key[..12]}: +{FormatMs(entry.DelayMilliseconds)}, uncertainty {uncertainty}; " +
                            $"{entry.MixFormat}; {entry.Transport}; saved {entry.CalibratedAtUtc:yyyy-MM-dd HH:mm} UTC");
                    }
                }

                break;
            }

            case "reset":
            {
                var endpoint = args.Single("endpoint");
                if (endpoint is null && args.Has("endpoint"))
                {
                    throw new UsageException("--endpoint requires a value; omit it to reset the whole profile.");
                }

                args.RejectUnknownOptions();
                store.Reset(profile, endpoint is null ? null : Find(resolve(), endpoint).Id);
                Console.WriteLine($"Calibration reset for {(endpoint is null ? $"profile '{profile}'" : $"endpoint '{endpoint}' in '{profile}'")}.");
                break;
            }

            default:
                throw new UsageException("Expected 'calibrate set', 'calibrate list', or 'calibrate reset'.");
        }

        return ExitCodes.Ok;
    }

    private static EndpointInfo Find(EndpointResolver resolver, string token) =>
        resolver.TryResolve(token, out var endpoint, out var error) ? endpoint : throw new UsageException(error);

    private static string FormatMs(double value) => value.ToString("0.###", CultureInfo.InvariantCulture) + " ms";
}
