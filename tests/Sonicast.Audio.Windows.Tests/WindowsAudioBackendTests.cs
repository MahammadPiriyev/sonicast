using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows.Tests;

public sealed class WindowsAudioBackendTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("10.0.20347", false)]
    [InlineData("10.0.20348", true)]
    [InlineData("10.0.26100", true)]
    public void ProcessLoopbackCapability_RequiresSupportedWindowsVersion(string? version, bool expected)
    {
        Assert.Equal(expected, WindowsAudioBackend.SupportsProcessLoopback(version is null ? null : Version.Parse(version)));
    }

    [Fact]
    public void EndpointLoopbackFactory_ReportsCapturedEndpointBeforeDeviceAccess()
    {
        var backend = new WindowsAudioBackend();
        var endpoint = new EndpointInfo { Id = "example", FriendlyName = "Example", State = EndpointState.Active };

        using IAudioSource source = backend.CreateEndpointLoopback(endpoint);

        Assert.Equal(endpoint.Id, source.CapturedEndpointId);
    }
}
