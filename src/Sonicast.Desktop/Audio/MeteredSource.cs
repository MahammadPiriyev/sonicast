using Sonicast.Core.Audio;

namespace Sonicast.Desktop.Audio;

internal sealed class MeteredSource(IAudioSource source, PlaybackRun run) : IAudioSource
{
    public string Description => source.Description;
    public string? CapturedEndpointId => source.CapturedEndpointId;
    public AudioFormat Format => source.Format;
    public long FramesProduced => source.FramesProduced;
    public Exception? Fault => source.Fault;

    public void Initialize() => source.Initialize();
    public void Start(IFrameWriter writer) => source.Start(new PeakWriter(writer, run));
    public void Stop() => source.Stop();
    public bool TryCompleteShutdown() => source.TryCompleteShutdown();
    public void Dispose() => source.Dispose();

    private sealed class PeakWriter(IFrameWriter writer, PlaybackRun run) : IFrameWriter
    {
        public int Channels => writer.Channels;

        public void Write(ReadOnlySpan<float> interleaved)
        {
            writer.Write(interleaved);
            var peak = 0f;
            foreach (var sample in interleaved)
            {
                var magnitude = Math.Abs(sample);
                if (magnitude > peak)
                {
                    peak = magnitude;
                }
            }

            run.PublishPeak(Math.Min(peak, 1f));
        }
    }
}
