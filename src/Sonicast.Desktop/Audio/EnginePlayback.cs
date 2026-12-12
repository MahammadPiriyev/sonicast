using System.Diagnostics;
using Sonicast.Core.Engine;

namespace Sonicast.Desktop.Audio;

internal static class EnginePlayback
{
    // The worker owns the engine for its entire lifetime. The UI only publishes gains and reads snapshots.
    public static void Run(SonicastEngine engine, PlaybackRun run, string[] outputIds,
        Func<string?> revalidate, Func<bool> routesChanged, string? notice)
    {
        string? error = null;
        try
        {
            run.Stop.ThrowIfCancellationRequested();
            var result = engine.Start();
            var snapshot = engine.GetSnapshot();
            if (result != EngineStartResult.Started)
            {
                error = snapshot.SourceFault ?? snapshot.Endpoints.FirstOrDefault(e => e.Error is not null)?.Error
                    ?? "No selected output could start.";
                return;
            }

            var nativeNotice = revalidate();
            var nextPoll = TimeSpan.Zero;
            var clock = Stopwatch.StartNew();
            float[]? appliedGains = null;
            var pipelines = outputIds.Select(id => engine.Pipelines.FirstOrDefault(p =>
                string.Equals(p.EndpointId, id, StringComparison.OrdinalIgnoreCase))).ToArray();
            while (!run.Stop.IsCancellationRequested)
            {
                var gains = run.Gains;
                if (gains != appliedGains)
                {
                    for (var index = 0; index < pipelines.Length; index++)
                    {
                        pipelines[index]?.SetGain(gains[index]);
                    }

                    appliedGains = gains;
                }

                if (routesChanged())
                {
                    nativeNotice = revalidate();
                }

                if (clock.Elapsed >= nextPoll)
                {
                    snapshot = engine.GetSnapshot();
                    run.Publish(new PlaybackState(snapshot, true, Notice: JoinMessages(notice, nativeNotice)));
                    nextPoll = clock.Elapsed + TimeSpan.FromMilliseconds(250);
                    if (engine.IsDead)
                    {
                        error = snapshot.SourceFault ?? "All selected outputs stopped. Open Diagnostics for details.";
                        break;
                    }
                }

                run.Stop.WaitHandle.WaitOne(30);
            }
        }
        catch (OperationCanceledException) when (run.Stop.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }
        finally
        {
            var hung = engine.Stop();
            var final = engine.GetSnapshot();
            error = JoinMessages(error ?? final.SourceFault, string.Join(" ", final.ShutdownErrors));
            if (hung.Count != 0)
            {
                run.Publish(new PlaybackState(final, Error: JoinMessages(error, "An audio device is still stopping. Quit Sonicast if it stays unresponsive.")));
                // Keep the engine lease until every outstanding render thread exits or the process is exiting.
                foreach (var pipeline in engine.Pipelines.Where(p => hung.Contains(p.EndpointId)))
                {
                    while (!run.Exit.IsCancellationRequested && !pipeline.Join(TimeSpan.FromMilliseconds(100)))
                    {
                    }

                    if (pipeline.Join(TimeSpan.Zero))
                    {
                        pipeline.Dispose();
                    }
                }
            }

            run.Publish(new PlaybackState(final, Error: error, Notice: notice));
        }
    }

    private static string? JoinMessages(string? first, string? second) =>
        string.IsNullOrWhiteSpace(first) ? (string.IsNullOrWhiteSpace(second) ? null : second)
        : string.IsNullOrWhiteSpace(second) ? first : $"{first} {second}";
}
