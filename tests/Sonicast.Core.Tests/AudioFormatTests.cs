using Sonicast.Core.Audio;

namespace Sonicast.Core.Tests;

public class AudioFormatTests
{
    [Fact]
    public void Float32_IsCanonical()
    {
        var f = AudioFormat.Float32(48000, 2);
        Assert.True(f.IsFloat32);
        Assert.Equal("48000 Hz, 2 ch, 32-bit float", f.ToString());
    }
}
