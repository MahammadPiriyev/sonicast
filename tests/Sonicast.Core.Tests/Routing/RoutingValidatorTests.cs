using Sonicast.Core.Endpoints;
using Sonicast.Core.Routing;

namespace Sonicast.Core.Tests.Routing;

public class RoutingValidatorTests
{
    private static readonly Guid BuiltIn = new("00000000-0000-0000-ffff-ffffffffffff");
    private static readonly Guid DeviceA = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DeviceB = new("22222222-2222-2222-2222-222222222222");

    private static EndpointInfo Ep(string id, string name = "Device", EndpointState state = EndpointState.Active,
        bool console = false, bool multimedia = false, bool comms = false, Guid? container = null) => new()
        {
            Id = id,
            FriendlyName = name,
            State = state,
            IsDefaultConsole = console,
            IsDefaultMultimedia = multimedia,
            IsDefaultCommunications = comms,
            ContainerId = container,
        };

    private static RoutingDecision Validate(SourceKind kind, string? sourceId, string[] targets, bool allowNative,
        params EndpointInfo[] endpoints) =>
        RoutingValidator.Validate(new RoutingRequest(kind, sourceId, targets, allowNative, endpoints));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R1_SourceEndpointAsTarget_IsHardBlock_EvenWithAllowNative(bool allowNative)
    {
        var d = Validate(SourceKind.EndpointLoopback, "a", ["a", "b"], allowNative, Ep("a"), Ep("b"));

        Assert.False(d.IsValid);
        Assert.Contains(d.Errors, e => e.StartsWith("R1", StringComparison.Ordinal));
        Assert.Empty(d.Targets);
    }

    [Fact]
    public void R1_IsCaseInsensitive()
    {
        var d = Validate(SourceKind.EndpointLoopback, "ABC", ["abc"], false, Ep("ABC"));

        Assert.Contains(d.Errors, e => e.StartsWith("R1", StringComparison.Ordinal));
    }

    [Fact]
    public void EndpointLoopback_WithDifferentTarget_IsValid_AndExposesSourceEndpoint()
    {
        var d = Validate(SourceKind.EndpointLoopback, "a", ["b"], false, Ep("a"), Ep("b"));

        Assert.True(d.IsValid);
        Assert.Equal("a", d.SourceEndpoint?.Id);
        Assert.Equal("b", Assert.Single(d.Targets).Id);
    }

    [Fact]
    public void EndpointLoopback_AllowsNativeTarget_BecauseR3IsProcessLoopbackOnly()
    {
        var d = Validate(SourceKind.EndpointLoopback, "a", ["b"], false, Ep("a"), Ep("b", console: true));

        Assert.True(d.IsValid);
        Assert.Empty(d.Warnings);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void R3_ProcessLoopback_RejectsNative_WithoutAllowNative(bool console, bool multimedia)
    {
        var d = Validate(SourceKind.ProcessLoopback, null, ["a", "b"], false,
            Ep("a", console: console, multimedia: multimedia), Ep("b"));

        Assert.False(d.IsValid);
        Assert.Contains(d.Errors, e => e.StartsWith("R3", StringComparison.Ordinal));
        Assert.Empty(d.Targets);
    }

    [Fact]
    public void R3_ProcessLoopback_AcceptsNativeWithWarning_WhenAllowNative()
    {
        var d = Validate(SourceKind.ProcessLoopback, null, ["a", "b"], true, Ep("a", console: true), Ep("b"));

        Assert.True(d.IsValid);
        Assert.Equal(2, d.Targets.Count);
        Assert.Contains(d.Warnings, w => w.StartsWith("R3", StringComparison.Ordinal));
    }

    [Fact]
    public void R3_CommunicationsDefaultOnly_IsNotNative()
    {
        var d = Validate(SourceKind.ProcessLoopback, null, ["a"], false, Ep("a", comms: true));

        Assert.True(d.IsValid);
        Assert.Empty(d.Warnings);
    }

    [Fact]
    public void Tone_AllowsNativeTarget_WithoutWarning()
    {
        var d = Validate(SourceKind.Tone, null, ["a"], false, Ep("a", console: true, multimedia: true));

        Assert.True(d.IsValid);
        Assert.Empty(d.Warnings);
        Assert.Null(d.SourceEndpoint);
    }

    [Fact]
    public void R4_SiblingContainer_WarnsButIsValid()
    {
        var d = Validate(SourceKind.EndpointLoopback, "a", ["b"], false,
            Ep("a", container: DeviceA), Ep("b", container: DeviceA));

        Assert.True(d.IsValid);
        Assert.Contains(d.Warnings, w => w.StartsWith("R4", StringComparison.Ordinal));
    }

    [Fact]
    public void R4_BuiltInContainer_NeverWarns()
    {
        var d = Validate(SourceKind.EndpointLoopback, "a", ["b"], false,
            Ep("a", container: BuiltIn), Ep("b", container: BuiltIn));

        Assert.True(d.IsValid);
        Assert.Empty(d.Warnings);
    }

    [Fact]
    public void R4_DifferentOrMissingContainers_DoNotWarn()
    {
        var different = Validate(SourceKind.EndpointLoopback, "a", ["b"], false,
            Ep("a", container: DeviceA), Ep("b", container: DeviceB));
        var missing = Validate(SourceKind.EndpointLoopback, "a", ["b"], false, Ep("a"), Ep("b"));
        var targetMissing = Validate(SourceKind.EndpointLoopback, "a", ["b"], false,
            Ep("a", container: DeviceA), Ep("b"));

        Assert.Empty(different.Warnings);
        Assert.Empty(missing.Warnings);
        Assert.Empty(targetMissing.Warnings);
    }

    [Fact]
    public void DuplicateTargets_AreRejected_CaseInsensitively()
    {
        var d = Validate(SourceKind.Tone, null, ["abc", "ABC"], false, Ep("abc"));

        Assert.False(d.IsValid);
        Assert.Contains(d.Errors, e => e.Contains("Duplicate", StringComparison.Ordinal));
    }

    [Fact]
    public void UnknownTarget_IsRejected_AndOtherTargetsStillReported()
    {
        var d = Validate(SourceKind.Tone, null, ["a", "missing"], false, Ep("a"));

        Assert.False(d.IsValid);
        Assert.Contains(d.Errors, e => e.Contains("missing", StringComparison.Ordinal));
        Assert.Empty(d.Targets);
    }

    [Theory]
    [InlineData(EndpointState.Disabled)]
    [InlineData(EndpointState.NotPresent)]
    [InlineData(EndpointState.Unplugged)]
    [InlineData(EndpointState.Unknown)]
    public void InactiveTarget_IsRejected(EndpointState state)
    {
        var d = Validate(SourceKind.Tone, null, ["a"], false, Ep("a", state: state));

        Assert.False(d.IsValid);
        Assert.Contains(d.Errors, e => e.Contains("not active", StringComparison.Ordinal));
    }

    [Fact]
    public void EmptyTargets_AreRejected()
    {
        var d = Validate(SourceKind.Tone, null, [], false, Ep("a"));

        Assert.False(d.IsValid);
        Assert.Contains(d.Errors, e => e.Contains("At least one target", StringComparison.Ordinal));
    }

    [Fact]
    public void TargetsKeepUserOrder_AndThereIsNoCountLimit()
    {
        var endpoints = Enumerable.Range(0, 200).Select(i => Ep($"id{i}")).ToArray();
        var ids = endpoints.Select(e => e.Id).Reverse().ToArray();

        var d = Validate(SourceKind.Tone, null, ids, false, endpoints);

        Assert.True(d.IsValid);
        Assert.Equal(ids, d.Targets.Select(t => t.Id));
    }

    [Fact]
    public void EndpointLoopback_SourceMissing_Inactive_OrNotGiven_IsRejected()
    {
        var missing = Validate(SourceKind.EndpointLoopback, "nope", ["b"], false, Ep("b"));
        var inactive = Validate(SourceKind.EndpointLoopback, "a", ["b"], false, Ep("a", state: EndpointState.Disabled), Ep("b"));
        var none = Validate(SourceKind.EndpointLoopback, null, ["b"], false, Ep("b"));
        var blank = Validate(SourceKind.EndpointLoopback, "  ", ["b"], false, Ep("b"));

        Assert.Contains(missing.Errors, e => e.Contains("not found", StringComparison.Ordinal));
        Assert.Contains(inactive.Errors, e => e.Contains("not active", StringComparison.Ordinal));
        Assert.Contains(none.Errors, e => e.Contains("requires a source endpoint", StringComparison.Ordinal));
        Assert.Contains(blank.Errors, e => e.Contains("requires a source endpoint", StringComparison.Ordinal));
        Assert.All(new[] { missing, inactive, none, blank }, d => Assert.False(d.IsValid));
    }

    [Theory]
    [InlineData(SourceKind.Tone)]
    [InlineData(SourceKind.ProcessLoopback)]
    public void SourceEndpoint_ForNonEndpointMode_IsRejected(SourceKind kind)
    {
        var d = Validate(kind, "a", ["a"], true, Ep("a"));

        Assert.False(d.IsValid);
        Assert.Contains(d.Errors, e => e.Contains("only valid for endpoint loopback", StringComparison.Ordinal));
    }

    [Fact]
    public void NullRequest_Throws() =>
        Assert.Throws<ArgumentNullException>(() => RoutingValidator.Validate(null!));

    [Theory]
    [InlineData(SourceKind.Tone, false, "t", "t", false)]
    [InlineData(SourceKind.Tone, true, "t", "t", false)]
    [InlineData(SourceKind.EndpointLoopback, false, "t", "t", false)]
    [InlineData(SourceKind.EndpointLoopback, true, "t", "t", false)]
    [InlineData(SourceKind.ProcessLoopback, false, "t", "t", true)]
    [InlineData(SourceKind.ProcessLoopback, false, "t", "T", true)]
    [InlineData(SourceKind.ProcessLoopback, false, "t", "other", false)]
    [InlineData(SourceKind.ProcessLoopback, false, "t", null, false)]
    [InlineData(SourceKind.ProcessLoopback, true, "t", "t", false)]
    [InlineData(SourceKind.ProcessLoopback, true, "t", "other", false)]
    public void MustMuteAfterDefaultChange_TruthTable(SourceKind kind, bool allowNative, string target, string? newDefault, bool expected) =>
        Assert.Equal(expected, RoutingValidator.MustMuteAfterDefaultChange(kind, target, newDefault, allowNative));
}
