using Sonicast.Cli;
using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows.Tests.Cli;

public sealed class CalibrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sonicast-calibration-test-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly EndpointInfo First = Endpoint("aabb1234");
    private static readonly EndpointInfo Second = Endpoint("bbaa1234");
    private static readonly EndpointInfo Unselected = Endpoint("aaaa3333");

    [Fact]
    public void SaveReadAndResetAreBatchedPerProfileWithNoRawEndpointIdentifier()
    {
        var store = new CalibrationStore(_root);
        store.Set("My_pair", First, 120, 6, Now);
        store.Set("MY_PAIR", Second, 0, null, Now);
        store.Set("other", First, 250, 12, Now);
        var entries = new CalibrationStore(_root).Read("my_pair").Entries;
        var saved = entries[CalibrationStore.Key(First.Id)];
        Assert.Equal(2, entries.Count);
        Assert.Equal(120, saved.DelayMilliseconds);
        Assert.Equal<double?>(6, saved.UncertaintyMilliseconds);
        Assert.Equal(Now, saved.CalibratedAtUtc);
        Assert.Equal(First.MixFormat, saved.MixFormat);
        Assert.DoesNotContain(First.Id, File.ReadAllText(Path.Combine(_root, "profile-my_pair.json")));

        store.Reset("my_pair", First.Id);
        Assert.Single(store.Read("my_pair").Entries);
        store.Reset("my_pair", null);
        Assert.Empty(store.Read("my_pair").Entries);
        Assert.Single(store.Read("other").Entries);
    }

    [Fact]
    public void TimingChangesAndStaleProfilesAreRejected()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 120, 6, Now);
        var saved = store.Read("pair").Entries[CalibrationStore.Key(First.Id)];
        Assert.Null(CalibrationStore.InvalidReason(saved, First, Now));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First with { MixFormat = AudioFormat.Float32(96_000, 2) }, Now));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First, Now.AddDays(31)));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First, Now.AddDays(-1)));
        Assert.NotNull(CalibrationStore.InvalidReason(saved, First with { State = EndpointState.Unplugged }, Now));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("a.b")]
    public void InvalidProfilePathIsRejected(string name)
    {
        var store = new CalibrationStore(_root);
        Assert.Throws<UsageException>(() => store.Read(name));
    }

    [Fact]
    public void CorruptProfileCanBeReset()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "profile-pair.json"), "{");
        var store = new CalibrationStore(_root);
        Assert.Throws<UsageException>(() => store.Read("pair"));
        store.Reset("pair", null);
        Assert.Empty(store.Read("pair").Entries);
    }

    [Fact]
    public void ExplicitDelayOverridesProfileAndEndpointsUseResolvedId()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 120, null, Now.AddDays(-31));
        store.Set("pair", Second, 30.5, null, Now);
        var options = SyncCommandOptions.Parse(ParsedArgs.Parse(
            ["start", "--sync", "--delay", "1=100", "--profile", "pair"]));
        var resolver = new EndpointResolver(new FakeCatalog(First, Second, Unselected));
        var delays = options.Resolve(resolver, [First, Second], store, Now, _ => { });
        Assert.Equal(100, delays[First.Id]);
        Assert.Equal(30.5, delays[Second.Id]);
    }

    [Fact]
    public void StaleProfileAndManualNonTargetAreRejectedBeforeAudioStarts()
    {
        var store = new CalibrationStore(_root);
        store.Set("pair", First, 120, null, Now.AddDays(-31));
        var resolver = new EndpointResolver(new FakeCatalog(First, Second, Unselected));
        var stale = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--profile", "pair"]));
        Assert.Throws<UsageException>(() => stale.Resolve(resolver, [First, Second], store, Now, _ => { }));
        var unselected = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--delay", "3=100"]));
        Assert.Throws<UsageException>(() => unselected.Resolve(resolver, [First, Second], null, Now, _ => { }));
    }

    [Theory]
    [InlineData("1=-20")]
    [InlineData("1=NaN")]
    [InlineData("1=Infinity")]
    [InlineData("1=1001")]
    public void InvalidDelayIsRejected(string setting)
    {
        var resolver = new EndpointResolver(new FakeCatalog(First, Second));
        var options = SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--sync", "--delay", setting]));
        Assert.Throws<UsageException>(() => options.Resolve(resolver, [First, Second], null, Now, _ => { }));
    }

    [Fact]
    public void DelayAndProfileRequireOptIn()
    {
        Assert.Throws<UsageException>(() => SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--delay", "1=10"])));
        Assert.Throws<UsageException>(() => SyncCommandOptions.Parse(ParsedArgs.Parse(["start", "--profile", "pair"])));
        Assert.False(SyncCommandOptions.Parse(ParsedArgs.Parse(["start"])).Enabled);
    }

    private static EndpointInfo Endpoint(string shortId) => new()
    {
        Id = $"{{0.0.0.00000000}}.{{{shortId}-0000-0000-0000-000000000000}}",
        FriendlyName = "Synthetic endpoint",
        State = EndpointState.Active,
        MixFormat = AudioFormat.Float32(48_000, 2),
    };

    private sealed class FakeCatalog(params EndpointInfo[] endpoints) : IEndpointCatalog
    {
        public IReadOnlyList<EndpointInfo> GetRenderEndpoints(bool includeInactive) => endpoints;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
