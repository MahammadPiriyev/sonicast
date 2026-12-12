namespace Sonicast.Cli;

/// <summary>Invalid command-line usage (exit code 1).</summary>
internal sealed class UsageException(string message) : Exception(message);
