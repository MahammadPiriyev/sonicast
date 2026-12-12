using Sonicast.Core.Endpoints;
using Sonicast.Core.Routing;

namespace Sonicast.Audio.Windows.Tests;

public sealed class WindowsEndpointInfoTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void R3_ProcessLoopback_RejectsNative_WithoutAllowNative(bool console, bool multimedia)
    {
        var native = Endpoint("a", console, multimedia);
        var decision = RoutingValidator.Validate(new RoutingRequest(
            SourceKind.ProcessLoopback, null, ["a", "b"], false, [native, Endpoint("b")]));

        Assert.False(decision.IsValid);
        Assert.Contains(decision.Errors, error => error.StartsWith("R3", StringComparison.Ordinal));
        Assert.Empty(decision.Targets);
    }

    [Fact]
    public void R3_CommunicationsDefaultOnly_IsNotNative()
    {
        var decision = RoutingValidator.Validate(new RoutingRequest(
            SourceKind.ProcessLoopback, null, ["a"], false, [Endpoint("a", communications: true)]));

        Assert.True(decision.IsValid);
        Assert.Empty(decision.Warnings);
    }

    [Fact]
    public void R4_BuiltInContainer_NeverWarns()
    {
        var builtIn = new Guid("00000000-0000-0000-ffff-ffffffffffff");
        var decision = RoutingValidator.Validate(new RoutingRequest(SourceKind.EndpointLoopback, "a", ["b"],
            false, [Endpoint("a", container: builtIn), Endpoint("b", container: builtIn)]));

        Assert.True(decision.IsValid);
        Assert.Empty(decision.Warnings);
    }

    private static WindowsEndpointInfo Endpoint(string id, bool console = false, bool multimedia = false,
        bool communications = false, Guid? container = null) =>
        new(console, multimedia, communications, container) { Id = id, FriendlyName = id, State = EndpointState.Active };
}
