namespace Sonicast.Cli;

internal static class HelpText
{
    public const string Text = """
        Sonicast - one stream, multiple devices.

        USAGE
          sonicast list [--all] [--json]
              Render endpoints. '#' is a 1-based index into the ACTIVE list; 'short' is a short ID.
          sonicast inspect <endpoint> [--json]
              All properties of one endpoint (OS-provided vs inferred).
          sonicast start --source <tone|process|app:<pid|name>|endpoint:<e>> --targets <e> [<e> ...] [options]
              Render one source to any number of endpoints, each through its own pipeline.
          sonicast diagnose [--json] [--capture-seconds <s>]
              Non-audible checks: environment, endpoints, render-format probe and shared-mode engine periods
              (Initialize only, never Start; a reduced period can affect other apps on that endpoint),
              optional process-loopback capture level probe (reads levels only, stores nothing).
          sonicast calibrate set --profile <name> --endpoint <e> --delay-ms <ms> [--uncertainty-ms <ms>]
                                 [--output-latency-ms <0..1000> [--output-latency-kind <measured|estimated>]]
          sonicast calibrate list --profile <name> [--json]
          sonicast calibrate reset --profile <name> [--endpoint <e>]
              Save, inspect, or reset local manual added delays and optional absolute output latency (default kind:
              estimated). No microphone or audio storage.
              Recheck profiles after a reconnect or format, codec, or routing change.

        <endpoint> / <e>: exact endpoint ID, list index (e.g. 2 or #2), or a unique short-ID prefix (>= 4 chars).
          Friendly names are never used for selection because they can be duplicated.

        START OPTIONS
          --source tone            Generated sine tone (safe default level 0.1 = -20 dBFS).
          --source process         Process loopback of all system audio EXCLUDING Sonicast's own process tree.
          --source app:<pid|name>  Process loopback of ONE application's process tree (name must match exactly one
                                   process). Sonicast and its ancestors are refused. Native-output rules apply as for process.
          --source endpoint:<e>    Loopback of endpoint <e>; <e> can never also be a target (rule R1, not overridable).
          --targets <e> [<e> ...]  One or more targets (space or comma separated). No fixed maximum.
          --duration <s>           Stop after <s> seconds (tone default: 10; capture default: until Ctrl+C).
          --frequency <hz>         Tone frequency (default 440).
          --amplitude <0..0.5>     Tone amplitude (default 0.1).
          --beep                   Short periodic beeps instead of a continuous tone (default 1 kHz, 40 ms every
                                   1000 ms) for judging offsets by ear or on a recording.
          --beep-interval-ms <ms>  Beep period, 100..10000 (requires --beep).
          --beep-ms <ms>           Beep length, 5..500, shorter than the period (requires --beep).
          --volume <e>=<0..1>      Per-endpoint software gain (repeatable). Never changes Windows volume.
          --latency-ms <ms>        Per-endpoint ring buffering target (default 60).
          --stats <s>              Print diagnostics every <s> seconds (default 2; 0 = only at the end).
          --sync                   Enable bounded drift correction on Sonicast-managed outputs.
          --delay <e>=<0..1000>    Added delay in milliseconds per managed target (repeatable; requires --sync).
          --profile <name>         Load a local calibration profile; explicit --delay overrides it (requires --sync).
                                   Mirror Mode cannot delay the original Windows playback; acoustic alignment is unverified.
          --mode <m>               synchronized (default) | low-latency | video (requires --sync). low-latency uses the
                                   smallest safe shared-mode period per endpoint (falls back silently where unsupported;
                                   can affect other apps on that endpoint). video prints an audio/video offset for a
                                   media player to apply; Sonicast cannot delay the video.
          --allow-native           Process and app modes only: allow the Windows default output as a target.
                                   WARNING: applications already play there, so audio is DUPLICATED.

        EXIT CODES
          0 ok   1 usage   2 invalid routing/configuration   3 no usable endpoint
          4 capture/source failure   5 another Sonicast instance is running   10 internal error

        Ctrl+C stops gracefully.
        """;
}
