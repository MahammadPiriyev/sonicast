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
            return parsed.Command switch
            {
                "list" => ListCommand.Run(parsed),
                "inspect" => InspectCommand.Run(parsed),
                "start" => StartCommand.Run(parsed),
                "diagnose" => DiagnoseCommand.Run(parsed),
                "help" or "--help" or "-h" or "/?" => Help(ExitCodes.Ok),
                _ => throw new UsageException($"Unknown command '{parsed.Command}'."),
            };
        }
        catch (UsageException ex)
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
