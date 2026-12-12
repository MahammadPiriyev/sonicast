using System.Runtime.InteropServices;
using Sonicast.Core.Audio;

namespace Sonicast.Audio.Windows;

/// <summary>Allocation-free conversion of interleaved capture samples to float32.</summary>
internal static class SampleConverter
{
    /// <summary>True when <see cref="ToFloat"/> can convert the given format.</summary>
    public static bool IsSupported(AudioFormat format) =>
        format.IsFloat32
        || (format.SampleType == SampleType.Pcm && format.BitsPerSample is 16 or 24 or 32);

    /// <summary>
    /// Converts <paramref name="frames"/> interleaved frames from <paramref name="source"/> (bytes in
    /// <paramref name="format"/>) into <paramref name="destination"/> (float32). Destination must hold
    /// <c>frames * format.Channels</c> floats.
    /// </summary>
    public static void ToFloat(ReadOnlySpan<byte> source, int frames, AudioFormat format, Span<float> destination)
    {
        var samples = frames * format.Channels;
        if (format.IsFloat32)
        {
            MemoryMarshal.Cast<byte, float>(source[..(samples * 4)]).CopyTo(destination);
            return;
        }

        switch (format.BitsPerSample)
        {
            case 16:
                for (var i = 0; i < samples; i++)
                {
                    destination[i] = BitConverter.ToInt16(source.Slice(i * 2, 2)) / 32768f;
                }

                break;
            case 24:
                for (var i = 0; i < samples; i++)
                {
                    var o = i * 3;
                    var v = (source[o] << 8) | (source[o + 1] << 16) | (source[o + 2] << 24); // sign in the top byte
                    destination[i] = v / 2147483648f;
                }

                break;
            case 32:
                for (var i = 0; i < samples; i++)
                {
                    destination[i] = BitConverter.ToInt32(source.Slice(i * 4, 4)) / 2147483648f;
                }

                break;
            default:
                throw new NotSupportedException($"Unsupported capture format: {format}");
        }
    }
}
