using Sonicast.Core.Endpoints;

namespace Sonicast.Core.Tests.Routing;

public class EndpointSelectorTests
{
    private static string MmId(string guidPrefix8, string suffix = "-0000-0000-0000-000000000000") =>
        $"{{0.0.0.00000000}}.{{{guidPrefix8}{suffix}}}";

    private static EndpointInfo Ep(string id, string name = "Speakers", EndpointState state = EndpointState.Active) => new()
    {
        Id = id,
        FriendlyName = name,
        State = state,
    };

    private static (string? Id, string Error) Resolve(string token, IReadOnlyList<EndpointInfo> all)
    {
        var active = all.Where(e => e.State == EndpointState.Active).ToList();
        return EndpointSelector.TryResolve(token, active, all, out var id, out var error) ? (id, error) : (null, error);
    }

    private static readonly EndpointInfo A = Ep(MmId("aaaa1111"), "A");
    private static readonly EndpointInfo B = Ep(MmId("bbbb2222"), "B");
    private static readonly EndpointInfo C = Ep(MmId("cccc3333"), "C");
    private static readonly EndpointInfo Off = Ep(MmId("dddd4444"), "Off", EndpointState.Disabled);

    [Fact]
    public void ExactId_Resolves_CaseInsensitively_AlsoForInactiveEndpoints()
    {
        var all = new[] { A, B, Off };

        Assert.Equal(B.Id, Resolve(B.Id, all).Id);
        Assert.Equal(B.Id, Resolve(B.Id.ToUpperInvariant(), all).Id);
        Assert.Equal(Off.Id, Resolve(Off.Id, all).Id);
    }

    [Theory]
    [InlineData("1", 0)]
    [InlineData("#1", 0)]
    [InlineData("2", 1)]
    [InlineData("#3", 2)]
    [InlineData("  2  ", 1)]
    public void Index_IsOneBased_OverActiveEndpointsOnly(string token, int expected)
    {
        var all = new[] { A, Off, B, C };   // active: A, B, C

        var active = new[] { A, B, C };
        Assert.Equal(active[expected].Id, Resolve(token, all).Id);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("4")]
    [InlineData("#0")]
    [InlineData("#4")]
    [InlineData("#999999")]
    [InlineData("999")]
    public void Index_OutOfRange_IsRejectedWithRange(string token)
    {
        var (id, error) = Resolve(token, [A, B, C]);

        Assert.Null(id);
        Assert.Contains("out of range", error, StringComparison.Ordinal);
    }

    [Fact]
    public void UniqueShortIdPrefix_Resolves_CaseInsensitively()
    {
        var all = new[] { A, B, C };

        Assert.Equal(B.Id, Resolve("bbbb", all).Id);
        Assert.Equal(B.Id, Resolve("BBBB22", all).Id);
        Assert.Equal(C.Id, Resolve("cccc3333", all).Id);
    }

    [Fact]
    public void NumericPrefix_OfAtLeastFourDigits_FallsThroughToShortIdMatching()
    {
        var numeric = Ep(MmId("12345678"));

        var (id, _) = Resolve("12345", [A, numeric]);

        Assert.Equal(numeric.Id, id);
    }

    [Fact]
    public void AmbiguousPrefix_IsRejected_AndLongerPrefixDisambiguates()
    {
        var x = Ep(MmId("abcd0001"));
        var y = Ep(MmId("abcd0002"));
        var all = new[] { x, y };

        var (id, error) = Resolve("abcd", all);

        Assert.Null(id);
        Assert.Contains("ambiguous", error, StringComparison.Ordinal);
        Assert.Equal(x.Id, Resolve("abcd0001", all).Id);
        Assert.Equal(y.Id, Resolve("abcd0002", all).Id);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("aa")]
    [InlineData("a")]
    public void TooShortToken_IsRejected(string token)
    {
        var (id, error) = Resolve(token, [A, B]);

        Assert.Null(id);
        Assert.Contains("4", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyToken_IsRejected(string token)
    {
        var (id, error) = Resolve(token, [A]);

        Assert.Null(id);
        Assert.Contains("Empty", error, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownPrefix_IsRejected()
    {
        var (id, error) = Resolve("ffff", [A, B]);

        Assert.Null(id);
        Assert.Contains("No endpoint matches", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ShortId_IsFirst8LowercaseHexOfLastGuid()
    {
        Assert.Equal("aaaa1111", EndpointSelector.ShortId(MmId("AAAA1111")));
        Assert.Equal(8, EndpointSelector.ShortId(A.Id).Length);
    }

    [Theory]
    [InlineData("plain-id")]
    [InlineData("{abc}")]
    [InlineData("")]
    public void ShortId_FallsBackToWholeId_WhenNotMmDeviceShaped(string id) =>
        Assert.Equal(id, EndpointSelector.ShortId(id));

    [Fact]
    public void ShortId_NullThrows() => Assert.Throws<ArgumentNullException>(() => EndpointSelector.ShortId(null!));

    [Fact]
    public void DuplicateFriendlyNames_AreResolvableOnlyByIdOrIndex()
    {
        var one = Ep(MmId("11110000"), "Speakers (Realtek)");
        var two = Ep(MmId("22220000"), "Speakers (Realtek)");
        var all = new[] { one, two };

        Assert.Null(Resolve("Speakers (Realtek)", all).Id);
        Assert.Equal(one.Id, Resolve(one.Id, all).Id);
        Assert.Equal(two.Id, Resolve("2", all).Id);
        Assert.Equal(two.Id, Resolve("2222", all).Id);
    }
}
