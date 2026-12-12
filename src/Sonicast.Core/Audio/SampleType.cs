namespace Sonicast.Core.Audio;

/// <summary>Sample representation of an audio format.</summary>
public enum SampleType
{
    /// <summary>Unknown or unsupported representation.</summary>
    Unknown,
    /// <summary>Signed integer PCM.</summary>
    Pcm,
    /// <summary>IEEE 754 floating point.</summary>
    Float,
}
