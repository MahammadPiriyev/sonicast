using Sonicast.Audio.Windows;

namespace Sonicast.Audio.Windows.Tests.Hardware;

[Trait("Category", "Hardware")]
public sealed class CaptureHardwareTests
{
    [Fact]
    public void ProcessLoopback_exclude_self_runs_for_one_second()
    {
        using var source = new ProcessLoopbackSource();
        source.Initialize();
        Assert.True(source.Format.IsFloat32);

        var writer = new HardwareSupport.CountingWriter(source.Format.Channels);
        source.Start(writer);
        Thread.Sleep(1000);
        source.Stop();
        source.Stop();

        Assert.Null(source.Fault);
        TestContext.Current.SendDiagnosticMessage(
            $"process loopback accepted=[{source.AcceptedFormat}] delivered=[{source.Format}] frames={writer.Frames} nonZeroSamples={writer.NonZeroSamples}");
    }

    [Fact]
    public void EndpointLoopback_default_endpoint_runs_for_one_second()
    {
        var endpoint = HardwareSupport.RequireDefaultEndpoint();
        using var source = new EndpointLoopbackSource(endpoint.Id, "default");
        source.Initialize();
        Assert.True(source.Format.IsFloat32);

        var writer = new HardwareSupport.CountingWriter(source.Format.Channels);
        source.Start(writer);
        Thread.Sleep(1000);
        source.Stop();
        source.Stop();

        Assert.Null(source.Fault);
        TestContext.Current.SendDiagnosticMessage(
            $"endpoint loopback native=[{source.NativeFormat}] delivered=[{source.Format}] frames={writer.Frames} nonZeroSamples={writer.NonZeroSamples}");
    }
}
