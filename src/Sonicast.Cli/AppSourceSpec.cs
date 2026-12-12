using System.Diagnostics;
using System.Globalization;
using Sonicast.Audio.Windows;

namespace Sonicast.Cli;

/// <summary>Parses <c>--source app:&lt;pid|name&gt;</c> into one process ID.</summary>
internal static class AppSourceSpec
{
    public const string Prefix = "app:";

    /// <summary>
    /// Resolves the token to a process ID. A number is used as the PID; a name must match exactly one running process
    /// (no list of process names is ever printed). Syntax errors throw <see cref="UsageException"/>; an unknown
    /// process or a refused target returns false with a message (exit code 2).
    /// </summary>
    public static bool TryResolve(
        string token,
        Func<string, IReadOnlyList<int>> findByName,
        Func<uint, bool> isRefused,
        Func<uint, bool> exists,
        out uint processId,
        out string error)
    {
        processId = 0;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new UsageException("--source app: needs a process ID or a process name, for example app:1234.");
        }

        if (token.All(char.IsAsciiDigit))
        {
            if (!uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid == 0 || pid > int.MaxValue)
            {
                throw new UsageException("The process ID after app: must be a positive 31-bit number.");
            }

            processId = pid;
        }
        else
        {
            var name = token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? token[..^4] : token;
            if (name.Length == 0 || name.IndexOfAny(['\\', '/', ':', '*', '?']) >= 0)
            {
                throw new UsageException("A process name after app: must be a plain executable name.");
            }

            var matches = findByName(name);
            if (matches.Count != 1)
            {
                error = matches.Count == 0
                    ? "No running process matches the given name."
                    : $"The given name matches {matches.Count} processes; use app:<pid> to choose one.";
                return false;
            }

            processId = (uint)matches[0];
        }

        if (isRefused(processId))
        {
            error = "R2: the process is Sonicast itself or one of its ancestors; capturing its process tree would feed back.";
            processId = 0;
            return false;
        }

        if (!exists(processId))
        {
            error = "No running process has the given ID.";
            processId = 0;
            return false;
        }

        return true;
    }

    public static bool TryResolve(string token, out uint processId, out string error) =>
        TryResolve(token, FindByName, ProcessTree.IsSelfOrAncestor, Exists, out processId, out error);

    private static IReadOnlyList<int> FindByName(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Select(p => p.Id).ToArray();
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }
    }

    private static bool Exists(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return !p.HasExited;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
