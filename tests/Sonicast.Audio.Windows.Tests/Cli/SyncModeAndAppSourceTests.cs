using Sonicast.Cli;
using Sonicast.Core.Synchronization;

namespace Sonicast.Audio.Windows.Tests.Cli;

public sealed class SyncModeAndAppSourceTests
{
    private static SyncCommandOptions Parse(params string[] args) => SyncCommandOptions.Parse(ParsedArgs.Parse(["start", .. args]));

    [Theory]
    [InlineData("synchronized", SyncMode.Synchronized)]
    [InlineData("low-latency", SyncMode.LowLatency)]
    [InlineData("LOW-LATENCY", SyncMode.LowLatency)]
    [InlineData("video", SyncMode.VideoSync)]
    public void ModeMapsToSyncMode(string text, SyncMode expected) =>
        Assert.Equal(expected, Parse("--sync", "--mode", text).Mode);

    [Fact]
    public void ModeDefaultsToSynchronized()
    {
        Assert.Equal(SyncMode.Synchronized, Parse("--sync").Mode);
        Assert.Equal(SyncMode.Synchronized, Parse().Mode);
    }

    [Fact]
    public void ModeWithoutSyncIsRejected()
    {
        var ex = Assert.Throws<UsageException>(() => Parse("--mode", "video"));
        Assert.Contains("--sync", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fast")]
    [InlineData("lowlatency")]
    public void UnknownModeIsRejected(string text) =>
        Assert.Throws<UsageException>(() => Parse("--sync", "--mode", text));

    [Fact]
    public void ModeWithoutValueOrWithTwoValuesIsRejected()
    {
        Assert.Throws<UsageException>(() => Parse("--sync", "--mode"));
        Assert.Throws<UsageException>(() => Parse("--sync", "--mode", "video", "low-latency"));
    }

    [Theory]
    [InlineData(SyncMode.Synchronized, "synchronized")]
    [InlineData(SyncMode.LowLatency, "low-latency")]
    [InlineData(SyncMode.VideoSync, "video")]
    public void ModeNamesRoundTrip(SyncMode mode, string name) =>
        Assert.Equal(name, Sonicast.Cli.Commands.StartCommand.ModeName(mode));

    private static bool Resolve(string token, int[] byName, Func<uint, bool>? refused, Func<uint, bool>? exists, out uint pid, out string error) =>
        AppSourceSpec.TryResolve(token, _ => byName, refused ?? (_ => false), exists ?? (_ => true), out pid, out error);

    [Fact]
    public void NumericProcessIdIsAccepted()
    {
        Assert.True(Resolve("1234", [], null, null, out var pid, out _));
        Assert.Equal(1234u, pid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("99999999999")]
    [InlineData("2147483648")]
    [InlineData("a/b")]
    [InlineData("..\\x")]
    public void MalformedAppTokenIsAUsageError(string token) =>
        Assert.Throws<UsageException>(() => Resolve(token, [], null, null, out _, out _));

    [Fact]
    public void NameMustMatchExactlyOneProcess()
    {
        Assert.True(Resolve("player.exe", [77], null, null, out var pid, out _));
        Assert.Equal(77u, pid);

        Assert.False(Resolve("player", [], null, null, out _, out var none));
        Assert.False(Resolve("player", [1, 2], null, null, out _, out var many));
        Assert.Contains("matches 2", many, StringComparison.Ordinal);
        Assert.DoesNotContain("player", none + many, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SelfAncestorAndMissingProcessesAreRefused()
    {
        Assert.False(Resolve("5", [], _ => true, null, out var pid, out var refused));
        Assert.Equal(0u, pid);
        Assert.StartsWith("R2", refused, StringComparison.Ordinal);
        Assert.False(Resolve("5", [], null, _ => false, out _, out var missing));
        Assert.Contains("No running process", missing, StringComparison.Ordinal);
    }

    [Fact]
    public void OwnProcessIdIsRefusedByTheRealGuard()
    {
        Assert.False(AppSourceSpec.TryResolve(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), out _, out var error));
        Assert.StartsWith("R2", error, StringComparison.Ordinal);
    }
}
