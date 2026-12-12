namespace Sonicast.Cli;

/// <summary>Process exit codes (documented in README and PHASE-02.md).</summary>
internal static class ExitCodes
{
    public const int Ok = 0;
    public const int Usage = 1;
    public const int InvalidRouting = 2;
    public const int NoUsableEndpoint = 3;
    public const int CaptureFailure = 4;
    public const int AlreadyRunning = 5;
    public const int InternalError = 10;
}
