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

    /// <summary>Capture-only and non-audible: activates INCLUDE mode for an unrelated, silent child process.</summary>
    [Fact]
    public void ApplicationLoopback_include_child_process_runs_without_fault()
    {
        if (!WindowsAudioBackend.SupportsProcessLoopback(Environment.OSVersion.Version))
        {
            Assert.Skip("Process loopback requires a newer Windows build.");
        }

        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c ping -n 8 127.0.0.1 >nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        try
        {
            using var source = new ApplicationLoopbackSource((uint)child.Id);
            source.Initialize();
            Assert.True(source.Format.IsFloat32);

            var writer = new HardwareSupport.CountingWriter(source.Format.Channels);
            source.Start(writer);
            Thread.Sleep(1000);
            source.Stop();
            source.Stop();

            Assert.Null(source.Fault);
            TestContext.Current.SendDiagnosticMessage(
                $"application loopback accepted=[{source.AcceptedFormat}] frames={writer.Frames} nonZeroSamples={writer.NonZeroSamples}");
        }
        finally
        {
            child.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void EnginePeriodProbe_reports_periods_without_starting()
    {
        var endpoint = HardwareSupport.RequireDefaultEndpoint();
        var result = EnginePeriodProbe.Probe(endpoint.Id);
        Assert.True(result.MixSampleRate > 0);
        Assert.Null(result.RegularError);
        TestContext.Current.SendDiagnosticMessage(
            $"periods default={result.DefaultPeriodFrames} fundamental={result.FundamentalPeriodFrames} min={result.MinPeriodFrames} max={result.MaxPeriodFrames} " +
            $"regularBuffer={result.RegularBufferFrames} lowPeriod={result.LowLatencyPeriodFrames} lowBuffer={result.LowLatencyBufferFrames} lowError={result.LowLatencyError}");
    }
}
