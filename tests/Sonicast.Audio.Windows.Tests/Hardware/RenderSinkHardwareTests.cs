using Sonicast.Audio.Windows;

namespace Sonicast.Audio.Windows.Tests.Hardware;

[Trait("Category", "Hardware")]
public sealed class RenderSinkHardwareTests
{
    [Fact]
    public void Initialize_and_dispose_without_start_is_silent_and_idempotent()
    {
        var endpoint = HardwareSupport.RequireDefaultEndpoint();
        var sink = new WasapiRenderSink(endpoint.Id, "default");
        sink.Initialize(48000);

        Assert.True(sink.Format.IsFloat32);
        Assert.Equal(48000, sink.Format.SampleRate);
        Assert.Equal(endpoint.MixFormat!.Value.Channels, sink.Format.Channels);
        Assert.True(sink.BufferFrames > 0);
        Assert.Equal(sink.BufferFrames, sink.GetWritableFrames() + sink.GetPaddingFrames());
        sink.TryGetTiming(out var timing); // Not started: position 0 is fine; must not throw.

        TestContext.Current.SendDiagnosticMessage(
            $"sink format=[{sink.Format}] bufferFrames={sink.BufferFrames} latencyMs={sink.StreamLatencyMilliseconds:F2} timing0={timing.DevicePositionFrames}");

        sink.Stop();
        sink.Dispose();
        sink.Dispose();
        sink.Stop();
    }

    /// <summary>
    /// Regression for review finding C1: written frames must actually be queued (padding grows). The stream is never
    /// started and the data is silence, so this is not audible.
    /// </summary>
    [Fact]
    public void Write_before_start_queues_frames_in_device_buffer()
    {
        var endpoint = HardwareSupport.RequireDefaultEndpoint();
        using var sink = new WasapiRenderSink(endpoint.Id, "default");
        sink.Initialize(48000);
        Assert.Equal(0, sink.GetPaddingFrames());

        var frames = Math.Min(480, sink.GetWritableFrames());
        sink.Write(new float[frames * sink.Format.Channels]);

        Assert.Equal(frames, sink.GetPaddingFrames());
        Assert.Equal(sink.BufferFrames - frames, sink.GetWritableFrames());
    }

    /// <summary>Initialize only (never started): the opt-in path either activates or falls back with a reason.</summary>
    [Fact]
    public void LowLatency_initialize_either_activates_or_falls_back_with_reason()
    {
        var endpoint = HardwareSupport.RequireDefaultEndpoint();
        using var sink = new WasapiRenderSink(endpoint.Id, "default", lowLatency: true);
        sink.Initialize(endpoint.MixFormat!.Value.SampleRate);

        Assert.True(sink.BufferFrames > 0);
        Assert.True(sink.LowLatencyActive || sink.LowLatencyFallbackReason is not null);
        Assert.NotNull(sink.DevicePeriodMilliseconds);
        Assert.Equal(sink.BufferFrames, sink.GetWritableFrames() + sink.GetPaddingFrames());
        TestContext.Current.SendDiagnosticMessage(
            $"lowLatency active={sink.LowLatencyActive} periodMs={sink.DevicePeriodMilliseconds:F2} buffer={sink.BufferFrames} fallback={sink.LowLatencyFallbackReason}");
    }

    [Fact]
    public void Dispose_after_failed_initialize_does_not_throw()
    {
        var sink = new WasapiRenderSink("{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}", "bogus");
        Assert.ThrowsAny<Exception>(() => sink.Initialize(48000));
        sink.Dispose();
    }
}
