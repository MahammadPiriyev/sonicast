using Sonicast.Core.Audio;
using Sonicast.Core.Endpoints;
using Sonicast.Audio.Windows;

namespace Sonicast.Audio.Windows.Tests.Hardware;

/// <summary>Shared helpers for real-device tests. Never exposes device names or IDs in output.</summary>
internal static class HardwareSupport
{
    /// <summary>Returns the default Multimedia render endpoint, or skips the test when there is none.</summary>
    public static EndpointInfo RequireDefaultEndpoint()
    {
        var endpoints = new WasapiEndpointCatalog().GetRenderEndpoints(includeInactive: false);
        var def = endpoints.FirstOrDefault(e => e.IsDefaultMultimedia);
        if (def is null)
        {
            Assert.Skip("No active default render endpoint on this machine.");
        }

        return def;
    }

    /// <summary>Counts frames and tracks non-zero samples; allocation-free Write.</summary>
    internal sealed class CountingWriter(int channels) : IFrameWriter
    {
        private long _frames;
        private long _nonZeroSamples;

        public int Channels { get; } = channels;

        public long Frames => Interlocked.Read(ref _frames);

        public long NonZeroSamples => Interlocked.Read(ref _nonZeroSamples);

        public void Write(ReadOnlySpan<float> interleaved)
        {
            long nz = 0;
            foreach (var s in interleaved)
            {
                if (s != 0f)
                {
                    nz++;
                }
            }

            Interlocked.Add(ref _frames, interleaved.Length / Channels);
            Interlocked.Add(ref _nonZeroSamples, nz);
        }
    }
}
