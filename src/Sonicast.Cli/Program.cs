using Sonicast.Audio.Windows;
using Sonicast.Cli.Commands;

namespace Sonicast.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        ParsedArgs parsed;
        try
        {
            parsed = ParsedArgs.Parse(args);
            var backend = new WindowsAudioBackend();
            return parsed.Command switch
            {
                "list" => ListCommand.Run(parsed, backend),
                "inspect" => InspectCommand.Run(parsed, backend),
                "start" => StartCommand.Run(parsed, backend),
                "diagnose" => DiagnoseCommand.Run(parsed, backend),
                "calibrate" => CalibrateCommand.Run(parsed, backend),
                "help" or "--help" or "-h" or "/?" => Help(ExitCodes.Ok),
                _ => throw new UsageException($"Unknown command '{parsed.Command}'."),
            };
        }
        catch (Exception ex) when (ex is UsageException or CalibrationException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            Console.Error.WriteLine("Run 'sonicast help' for usage.");
            return ExitCodes.Usage;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"internal error: {ex.GetType().Name}: {ex.Message}");
            return ExitCodes.InternalError;
        }
    }

    private static int Help(int code)
    {
        Console.WriteLine(HelpText.Text);
        return code;
    }
}
