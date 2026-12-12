using Sonicast.Audio.Windows;

namespace Sonicast.Cli.Commands;

internal static class InspectCommand
{
    public static int Run(ParsedArgs args, WindowsAudioBackend backend)
    {
        var json = args.Has("json");
        var token = args.Single("endpoint") ?? (args.Positionals.Count == 1 ? args.Positionals[0] : null);
        args.RejectUnknownOptions();
        if (token is null)
        {
            throw new UsageException("'inspect' needs one endpoint: sonicast inspect <endpoint> (or --endpoint <endpoint>).");
        }

        var resolver = new EndpointResolver(backend.Endpoints);
        if (!resolver.TryResolve(token, out var endpoint, out var error))
        {
            Console.Error.WriteLine("error: " + error);
            return ExitCodes.InvalidRouting;
        }

        var e = (WindowsEndpointInfo)endpoint;
        if (json)
        {
            Output.WriteJson(new
            {
                osProvided = new
                {
                    id = e.Id,
                    name = e.FriendlyName,
                    state = e.State,
                    defaultConsole = e.IsDefaultConsole,
                    defaultMultimedia = e.IsDefaultMultimedia,
                    defaultCommunications = e.IsDefaultCommunications,
                    mixFormat = e.MixFormat,
                    formFactor = e.FormFactor,
                    containerId = e.ContainerId,
                },
                inferred = new { transport = e.Transport, transportEvidence = e.TransportEvidence, native = e.IsNative },
            });
            return ExitCodes.Ok;
        }

        var f = e.MixFormat;
        Console.WriteLine("OS-provided");
        Console.WriteLine($"  id                 {e.Id}");
        Console.WriteLine($"  short id           {Sonicast.Core.Endpoints.EndpointSelector.ShortId(e.Id)}");
        Console.WriteLine($"  name               {e.FriendlyName}");
        Console.WriteLine($"  state              {e.State}");
        Console.WriteLine($"  default            {Output.Flags(e)}");
        Console.WriteLine($"  form factor        {e.FormFactor ?? "-"}");
        Console.WriteLine($"  container id       {e.ContainerId?.ToString() ?? "-"}");
        Console.WriteLine($"  mix format         {f?.ToString() ?? "- (unavailable)"}");
        if (f is { } mf)
        {
            Console.WriteLine($"    sample rate      {mf.SampleRate} Hz");
            Console.WriteLine($"    channels         {mf.Channels} (mask 0x{mf.ChannelMask:X})");
            Console.WriteLine($"    representation   {mf.BitsPerSample}-bit {mf.SampleType}");
        }

        Console.WriteLine("Inferred");
        Console.WriteLine($"  transport          {e.Transport}{(e.TransportEvidence is null ? string.Empty : $" ({e.TransportEvidence})")}");
        Console.WriteLine($"  native (D-010)     {(e.IsNative ? "yes - Windows default output (Console/Multimedia)" : "no")}");
        return ExitCodes.Ok;
    }
}
