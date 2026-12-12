using Sonicast.Core.Endpoints;
using Sonicast.Audio.Windows;

namespace Sonicast.Audio.Windows.Tests.Hardware;

[Trait("Category", "Hardware")]
public sealed class EndpointCatalogHardwareTests
{
    [Fact]
    public void Enumerates_unique_render_endpoints_with_mix_formats()
    {
        var catalog = new WasapiEndpointCatalog();
        var active = catalog.GetRenderEndpoints(includeInactive: false);
        var all = catalog.GetRenderEndpoints(includeInactive: true);

        Assert.NotEmpty(active);
        Assert.All(active, e => Assert.Equal(EndpointState.Active, e.State));
        Assert.All(active, e => Assert.NotNull(e.MixFormat));
        Assert.Equal(all.Count, all.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.True(all.Count >= active.Count);

        // Order contract: active endpoints first.
        var firstInactive = all.ToList().FindIndex(e => e.State != EndpointState.Active);
        if (firstInactive >= 0)
        {
            Assert.All(all.Skip(firstInactive), e => Assert.NotEqual(EndpointState.Active, e.State));
        }

        // Counts only: no names or IDs in output.
        TestContext.Current.SendDiagnosticMessage(
            $"endpoints active={active.Count} all={all.Count} defaultMultimedia={active.Count(e => e.IsDefaultMultimedia)} " +
            $"transports={string.Join(',', all.GroupBy(e => e.Transport).Select(g => $"{g.Key}:{g.Count()}"))} " +
            $"formats={string.Join(',', active.Select(e => e.MixFormat!.Value.ToString()).Distinct())}");
    }
}
