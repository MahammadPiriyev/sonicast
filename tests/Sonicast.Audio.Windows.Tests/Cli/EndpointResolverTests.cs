using Sonicast.Cli;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows.Tests.Cli;

public class EndpointResolverTests
{
    private sealed class FakeCatalog(params EndpointInfo[] endpoints) : IEndpointCatalog
    {
        public IReadOnlyList<EndpointInfo> GetRenderEndpoints(bool includeInactive) =>
            includeInactive ? endpoints : endpoints.Where(e => e.State == EndpointState.Active).ToArray();
    }

    private static EndpointInfo Ep(string guid8, EndpointState state = EndpointState.Active) => new()
    {
        Id = $"{{0.0.0.00000000}}.{{{guid8}-0000-0000-0000-000000000000}}",
        FriendlyName = "Same name",
        State = state,
    };

    [Fact]
    public void IndexAndPrefix_ResolveAgainstTheSameSnapshot_AsList()
    {
        var a = Ep("aaaa1111");
        var off = Ep("bbbb2222", EndpointState.Disabled);
        var c = Ep("cccc3333");
        var resolver = new EndpointResolver(new FakeCatalog(a, off, c));

        Assert.Equal(2, resolver.Active.Count);
        Assert.Equal(3, resolver.All.Count);
        Assert.True(resolver.TryResolve("2", out var second, out _));
        Assert.Equal(c.Id, second.Id);
        Assert.True(resolver.TryResolve("bbbb", out var inactive, out _));
        Assert.Equal(off.Id, inactive.Id);
        Assert.True(resolver.TryResolve(a.Id, out var exact, out _));
        Assert.Same(a, exact);
    }

    [Fact]
    public void UnknownToken_ReturnsFalseWithError()
    {
        var resolver = new EndpointResolver(new FakeCatalog(Ep("aaaa1111")));

        Assert.False(resolver.TryResolve("9", out _, out var error));
        Assert.NotEmpty(error);
    }
}
