namespace Sonicast.Cli;

internal static class HelpText
{
    public const string Text = """
        Sonicast (Phase 02 proof of concept) - one stream, multiple devices.

        USAGE
          sonicast list [--all] [--json]
              Render endpoints. '#' is a 1-based index into the ACTIVE list; 'short' is a short ID.
          sonicast inspect <endpoint> [--json]
              All properties of one endpoint (OS-provided vs inferred).
          sonicast start --source <tone|process|endpoint:<e>> --targets <e> [<e> ...] [options]
              Render one source to any number of endpoints, each through its own pipeline.
          sonicast diagnose [--json] [--capture-seconds <s>]
              Non-audible checks: environment, endpoints, render-format probe (Initialize only, never Start),
              optional process-loopback capture level probe (reads levels only, stores nothing).

        <endpoint> / <e>: exact endpoint ID, list index (e.g. 2 or #2), or a unique short-ID prefix (>= 4 chars).
          Friendly names are never used for selection because they can be duplicated.

        START OPTIONS
          --source tone            Generated sine tone (safe default level 0.1 = -20 dBFS).
          --source process         Process loopback of all system audio EXCLUDING Sonicast's own process tree.
          --source endpoint:<e>    Loopback of endpoint <e>; <e> can never also be a target (rule R1, not overridable).
          --targets <e> [<e> ...]  One or more targets (space or comma separated). No fixed maximum.
          --duration <s>           Stop after <s> seconds (tone default: 10; capture default: until Ctrl+C).
          --frequency <hz>         Tone frequency (default 440).
          --amplitude <0..0.5>     Tone amplitude (default 0.1).
          --volume <e>=<0..1>      Per-endpoint software gain (repeatable). Never changes Windows volume.
          --latency-ms <ms>        Per-endpoint ring buffering target (default 60).
          --stats <s>              Print diagnostics every <s> seconds (default 2; 0 = only at the end).
          --allow-native           Process mode only: allow the Windows default output as a target.
                                   WARNING: applications already play there, so audio is DUPLICATED.

        EXIT CODES
          0 ok   1 usage   2 invalid routing/configuration   3 no usable endpoint
          4 capture/source failure   5 another Sonicast instance is running   10 internal error

        Ctrl+C stops gracefully.
        """;
}
