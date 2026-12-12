namespace Sonicast.Audio.Windows.Tests;

public class EnginePeriodSelectionTests
{
    [Theory]
    [InlineData(128u, 128u, 4800u, 48000, 256u)] // min 2.67 ms is below the 3 ms floor (144 frames): next multiple of 128
    [InlineData(480u, 480u, 4800u, 48000, 480u)] // min 10 ms is above the floor and is used as is
    [InlineData(48u, 96u, 4800u, 48000, 144u)]   // floor 144 frames is a multiple of 48
    [InlineData(100u, 100u, 400u, 44100, 200u)]  // floor 133 frames rounds up to 200
    public void ChoosesSmallestLegalPeriodAtOrAboveTheFloor(uint fundamental, uint min, uint max, int rate, uint expected) =>
        Assert.Equal(expected, EnginePeriodProbe.ChooseLowLatencyPeriod(fundamental, min, max, rate));

    [Theory]
    [InlineData(0u, 128u, 480u, 48000)]
    [InlineData(128u, 0u, 480u, 48000)]
    [InlineData(128u, 480u, 128u, 48000)]
    [InlineData(128u, 128u, 130u, 48000)]  // no multiple of 128 at or above the floor fits under max
    [InlineData(128u, 128u, 480u, 0)]
    public void ReturnsNullWhenNoLegalPeriodExists(uint fundamental, uint min, uint max, int rate) =>
        Assert.Null(EnginePeriodProbe.ChooseLowLatencyPeriod(fundamental, min, max, rate));
}
