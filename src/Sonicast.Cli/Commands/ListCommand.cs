using Sonicast.Core.Endpoints;
using Sonicast.Audio.Windows;

namespace Sonicast.Cli.Commands;

internal static class ListCommand
{
    public static int Run(ParsedArgs args, WindowsAudioBackend backend)
    {
        var all = args.Has("all");
        var json = args.Has("json");
        args.RejectUnknownOptions();
        if (args.Positionals.Count > 0)
        {
            throw new UsageException("'list' takes no positional arguments.");
        }

        var endpoints = backend.Endpoints.GetRenderEndpoints(includeInactive: true);
        var rows = new List<object>();
        var index = 0;
        foreach (var e in endpoints)
        {
            var active = e.State == EndpointState.Active;
            if (!active && !all)
            {
                continue;
            }

            rows.Add(new
            {
                index = active ? ++index : (int?)null,
                shortId = EndpointSelector.ShortId(e.Id),
                id = e.Id,
                name = e.FriendlyName,
                state = e.State,
                defaultConsole = e.IsDefaultConsole,
                defaultMultimedia = e.IsDefaultMultimedia,
                defaultCommunications = e.IsDefaultCommunications,
                native = e.IsNative,
                transport = e.Transport,
                mixFormat = e.MixFormat?.ToString(),
            });
        }

        if (json)
        {
            Output.WriteJson(rows);
            return ExitCodes.Ok;
        }

        if (endpoints.Count == 0)
        {
            Console.WriteLine("No render endpoints found.");
            return ExitCodes.Ok;
        }

        Console.WriteLine($"{"#",3}  {"short",-8}  {"state",-10}  {"default",-9}  {"transport",-14}  {"mix format",-40}  name");
        index = 0;
        foreach (var e in endpoints)
        {
            var active = e.State == EndpointState.Active;
            if (!active && !all)
            {
                continue;
            }

            var idx = active ? (++index).ToString(System.Globalization.CultureInfo.InvariantCulture) : "-";
            Console.WriteLine($"{idx,3}  {EndpointSelector.ShortId(e.Id),-8}  {e.State,-10}  {Output.Flags(e),-9}  {e.Transport,-14}  {Output.Truncate(e.MixFormat?.ToString() ?? "-", 40),-40}  {e.FriendlyName}");
        }

        Console.WriteLine();
        Console.WriteLine("default: C = Console, M = Multimedia, Comm = Communications. C/M is the 'native' endpoint (D-010).");
        Console.WriteLine("transport is inferred and may be Unknown; Unknown endpoints are fully usable.");
        if (!all)
        {
            Console.WriteLine("Inactive endpoints are hidden; use --all.");
        }

        return ExitCodes.Ok;
    }
}
