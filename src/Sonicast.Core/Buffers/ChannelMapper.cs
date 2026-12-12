namespace Sonicast.Core.Buffers;

/// <summary>
/// Maps interleaved float32 frames from the canonical source layout to an endpoint layout, applies gain and
/// hard-clamps every output sample to <c>[-1, 1]</c> (safety ceiling, rule R9).
/// </summary>
/// <remarks>
/// <para>Rules, in order of precedence:</para>
/// <list type="number">
/// <item>Same channel count: straight copy.</item>
/// <item>Stereo source, mono destination: <c>(L + R) / 2</c>.</item>
/// <item>Mono source, multichannel destination: the sample goes to front-left and front-right.</item>
/// <item>Stereo source, destination with 2+ channels: front-left = L, front-right = R; every other channel
/// (centre, LFE, surrounds) is silent. This is deliberate proof-of-concept behaviour: no upmixing.</item>
/// <item>Otherwise: destination channel <c>i</c> = source channel <c>i</c> when <c>i &lt; sourceChannels</c>,
/// else silence.</item>
/// </list>
/// <para>Front-left/front-right indices follow <c>destinationChannelMask</c> (WAVEFORMATEXTENSIBLE
/// <c>dwChannelMask</c>: channel order is ascending speaker-bit order, <c>SPEAKER_FRONT_LEFT = 0x1</c>,
/// <c>SPEAKER_FRONT_RIGHT = 0x2</c>). Because these are the two lowest bits, front-left/right are channels 0
/// and 1 whenever the mask contains them; a mask of 0 (unknown) or one lacking them uses channels 0 and 1 too. NaN output samples become 0. All routing is precomputed in the constructor; <see cref="Map"/> is
/// allocation free and safe on audio threads. Instances are immutable and may be shared.</para>
/// </remarks>
public sealed class ChannelMapper
{
    // Source channel index for each destination channel; -1 = silence. Unused when _stereoToMono is set.
    private readonly int[] _sourceIndex;
    private readonly bool _stereoToMono;

    /// <summary>Precomputes the routing for a source/destination layout pair.</summary>
    /// <param name="sourceChannels">Source channel count; must be positive.</param>
    /// <param name="destinationChannels">Destination channel count; must be positive.</param>
    /// <param name="destinationChannelMask">Destination speaker mask, or 0 if unknown.</param>
    /// <exception cref="ArgumentOutOfRangeException">A channel count is not positive.</exception>
    public ChannelMapper(int sourceChannels, int destinationChannels, int destinationChannelMask)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceChannels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(destinationChannels);

        SourceChannels = sourceChannels;
        DestinationChannels = destinationChannels;
        DestinationChannelMask = destinationChannelMask;
        _sourceIndex = new int[destinationChannels];
        _sourceIndex.AsSpan().Fill(-1);

        if (sourceChannels == destinationChannels)
        {
            for (int i = 0; i < destinationChannels; i++)
            {
                _sourceIndex[i] = i;
            }
        }
        else if (sourceChannels == 2 && destinationChannels == 1)
        {
            _stereoToMono = true;
        }
        else if (sourceChannels <= 2 && destinationChannels >= 2)
        {
            // FL and FR are the two lowest speaker bits, so when the mask contains both they are always
            // channels 0 and 1; an unknown mask (0) or one lacking them falls back to the same indices.
            _sourceIndex[0] = 0;
            _sourceIndex[1] = sourceChannels == 2 ? 1 : 0;
        }
        else
        {
            int shared = Math.Min(sourceChannels, destinationChannels);
            for (int i = 0; i < shared; i++)
            {
                _sourceIndex[i] = i;
            }
        }
    }

    /// <summary>Source channel count.</summary>
    public int SourceChannels { get; }

    /// <summary>Destination channel count.</summary>
    public int DestinationChannels { get; }

    /// <summary>Destination speaker mask as supplied (0 = unknown).</summary>
    public int DestinationChannelMask { get; }

    /// <summary>
    /// Maps <paramref name="frames"/> frames, applies <paramref name="gain"/> and clamps to <c>[-1, 1]</c>.
    /// Zero allocations.
    /// </summary>
    /// <param name="source">Interleaved source; at least <c>frames * SourceChannels</c> samples.</param>
    /// <param name="destination">Interleaved destination; at least <c>frames * DestinationChannels</c> samples.</param>
    /// <param name="frames">Number of frames to map; non-negative.</param>
    /// <param name="gain">Linear gain applied before clamping.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frames"/> is negative.</exception>
    /// <exception cref="ArgumentException">A span is too short.</exception>
    public void Map(ReadOnlySpan<float> source, Span<float> destination, int frames, float gain)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        if (source.Length < (long)frames * SourceChannels)
        {
            throw new ArgumentException("Source is shorter than frames * SourceChannels.", nameof(source));
        }

        if (destination.Length < (long)frames * DestinationChannels)
        {
            throw new ArgumentException("Destination is shorter than frames * DestinationChannels.", nameof(destination));
        }

        int sc = SourceChannels;
        int dc = DestinationChannels;
        if (_stereoToMono)
        {
            float half = gain * 0.5f;
            for (int f = 0; f < frames; f++)
            {
                destination[f] = Clamp((source[2 * f] + source[(2 * f) + 1]) * half);
            }

            return;
        }

        int[] map = _sourceIndex;
        for (int f = 0; f < frames; f++)
        {
            int s = f * sc;
            int d = f * dc;
            for (int c = 0; c < dc; c++)
            {
                int index = map[c];
                destination[d + c] = index < 0 ? 0f : Clamp(source[s + index] * gain);
            }
        }
    }

    private static float Clamp(float value)
    {
        if (value > 1f)
        {
            return 1f;
        }

        if (value < -1f)
        {
            return -1f;
        }

        // NaN fails both comparisons above; never let it reach a device.
        return float.IsNaN(value) ? 0f : value;
    }
}
