namespace Sonicast.Core.Audio;

/// <summary>
/// An audio format description that is independent of NAudio and WASAPI types.
/// </summary>
/// <param name="SampleRate">Frames per second.</param>
/// <param name="Channels">Interleaved channel count.</param>
/// <param name="SampleType">Sample representation.</param>
/// <param name="BitsPerSample">Container bits per sample (e.g. 16, 24, 32).</param>
/// <param name="ChannelMask">WAVEFORMATEXTENSIBLE speaker mask, or 0 when unknown.</param>
public readonly record struct AudioFormat(int SampleRate, int Channels, SampleType SampleType, int BitsPerSample, int ChannelMask = 0)
{
    /// <summary>Creates the canonical internal format: interleaved float32.</summary>
    public static AudioFormat Float32(int sampleRate, int channels) => new(sampleRate, channels, SampleType.Float, 32);

    /// <summary>True when this is interleaved 32-bit float.</summary>
    public bool IsFloat32 => SampleType == SampleType.Float && BitsPerSample == 32;

    /// <inheritdoc />
    public override string ToString()
    {
        var type = SampleType switch
        {
            SampleType.Float => "float",
            SampleType.Pcm => "pcm",
            _ => "unknown",
        };
        var mask = ChannelMask != 0 ? $" mask=0x{ChannelMask:X}" : string.Empty;
        return $"{SampleRate} Hz, {Channels} ch, {BitsPerSample}-bit {type}{mask}";
    }
}
