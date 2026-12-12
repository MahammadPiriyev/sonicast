using Sonicast.Cli;

namespace Sonicast.Audio.Windows.Tests.Cli;

public class ParsedArgsTests
{
    private static ParsedArgs Parse(params string[] args) => ParsedArgs.Parse(args);

    [Fact]
    public void NoArguments_DefaultsToHelp() => Assert.Equal("help", Parse().Command);

    [Fact]
    public void Command_IsLowercased_AndPositionalsCollected()
    {
        var a = Parse("INSPECT", "2", "x");

        Assert.Equal("inspect", a.Command);
        Assert.Equal(["2", "x"], a.Positionals);
    }

    [Fact]
    public void Targets_SpaceSeparated() =>
        Assert.Equal(["1", "2", "3"], Parse("start", "--targets", "1", "2", "3").Values("targets"));

    [Fact]
    public void Targets_CommaSeparated_WithSpacesTrimmed() =>
        Assert.Equal(["1", "2", "3"], Parse("start", "--targets", "1, 2,3").Values("targets"));

    [Fact]
    public void Targets_MixedCommaAndSpace() =>
        Assert.Equal(["1", "2", "3", "4"], Parse("start", "--targets", "1,2", "3", "4").Values("targets"));

    [Fact]
    public void Targets_InlineValue_AndRepeatedOption() =>
        Assert.Equal(["1", "2", "3"], Parse("start", "--targets=1,2", "--targets", "3").Values("targets"));

    [Fact]
    public void ManyTargets_AreNotCapped()
    {
        var ids = Enumerable.Range(1, 500).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        Assert.Equal(ids, Parse(["start", "--targets", .. ids]).Values("targets"));
    }

    [Fact]
    public void OptionNames_AreCaseInsensitive()
    {
        var a = Parse("start", "--TARGETS", "1");

        Assert.True(a.Has("targets"));
        Assert.Equal(["1"], a.Values("Targets"));
    }

    [Fact]
    public void Flag_HasIsTrue_AbsentIsFalse()
    {
        var a = Parse("start", "--allow-native");

        Assert.True(a.Has("allow-native"));
        Assert.False(a.Has("stats"));
        Assert.Empty(a.Values("stats"));
    }

    [Fact]
    public void Single_WithTwoValues_ThrowsUsage() =>
        Assert.Throws<UsageException>(() => Parse("start", "--source", "tone", "process").Single("source"));

    [Fact]
    public void Single_ReturnsValueOrNull()
    {
        var a = Parse("start", "--source=endpoint:2");

        Assert.Equal("endpoint:2", a.Single("source"));
        Assert.Null(a.Single("missing"));
    }

    [Fact]
    public void UnknownOption_IsRejected_AfterConsumingKnownOnes()
    {
        var a = Parse("start", "--targets", "1", "--bogus", "2");
        _ = a.Values("targets");

        var ex = Assert.Throws<UsageException>(a.RejectUnknownOptions);
        Assert.Contains("--bogus", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectUnknownOptions_Passes_WhenEverythingWasRead()
    {
        var a = Parse("start", "--targets", "1", "--allow-native");
        _ = a.Values("targets");
        _ = a.Has("allow-native");

        a.RejectUnknownOptions();
    }

    [Fact]
    public void Number_ParsesInvariantCulture_AndNullWhenAbsent()
    {
        var a = Parse("start", "--duration", "2.5");

        Assert.Equal(2.5, a.Number("duration", 0, 10));
        Assert.Null(a.Number("stats", 0, 10));
    }

    [Theory]
    [InlineData("--duration", "-1")]
    [InlineData("--duration", "3601")]
    [InlineData("--duration", "abc")]
    [InlineData("--duration", "NaN")]
    [InlineData("--duration", "Infinity")]
    [InlineData("--duration", "1e999")]
    public void Number_OutOfRangeOrInvalid_ThrowsUsage(string option, string value)
    {
        var a = Parse("start", option, value);

        var ex = Assert.Throws<UsageException>(() => a.Number("duration", 0, 3600));
        Assert.Contains("--duration", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Number_Boundaries_AreInclusive()
    {
        Assert.Equal(0, Parse("start", "--v", "0").Number("v", 0, 1));
        Assert.Equal(1, Parse("start", "--v=1").Number("v", 0, 1));
    }

    [Theory]
    [InlineData("--duration")]
    [InlineData("--duration=")]
    public void Number_WithoutValue_ThrowsRequiresValue(string option)
    {
        var a = Parse("start", option);

        var ex = Assert.Throws<UsageException>(() => a.Number("duration", 0, 10));
        Assert.Contains("requires a value", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Number_NegativeValueAfterSpace_IsAValueNotAnOption()
    {
        var a = Parse("start", "--offset", "-5");

        Assert.Equal(-5, a.Number("offset", -100, 100));
    }

    [Fact]
    public void Number_WithTwoValues_ThrowsSingleValueUsage()
    {
        var a = Parse("start", "--duration", "1", "2");

        Assert.Throws<UsageException>(() => a.Number("duration", 0, 10));
    }
}
