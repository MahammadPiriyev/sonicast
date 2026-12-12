using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows;

/// <summary>
/// <see cref="IEndpointVolume"/> over IAudioEndpointVolume and IAudioMeterInformation. Changes made through this
/// object carry a private event context, so their notifications are not echoed back through <see cref="Changed"/>.
/// Ownership: this object owns the device and its COM interfaces; <see cref="Dispose"/> unregisters first.
/// </summary>
public sealed class WasapiEndpointVolume : IEndpointVolume
{
    private readonly Guid _context = Guid.NewGuid();
    private readonly MMDevice _device;
    private readonly AudioEndpointVolume _volume;
    private readonly AudioMeterInformation? _meter;
    private int _disposed;

    private WasapiEndpointVolume(MMDevice device, AudioEndpointVolume volume, AudioMeterInformation? meter)
    {
        _device = device;
        _volume = volume;
        _meter = meter;
        _volume.NotificationGuid = _context;
        _volume.OnVolumeNotification += OnNotification;
    }

    /// <inheritdoc />
    public event Action<float, bool>? Changed;

    /// <inheritdoc />
    public float Volume => _volume.MasterVolumeLevelScalar;

    /// <inheritdoc />
    public bool Muted => _volume.Mute;

    /// <summary>Opens the endpoint's volume control, or returns null when Windows does not expose one.</summary>
    public static WasapiEndpointVolume? TryOpen(string endpointId)
    {
        MMDevice? device = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            device = enumerator.GetDevice(endpointId);
            if (device.State != DeviceState.Active)
            {
                device.Dispose();
                return null;
            }

            var volume = device.AudioEndpointVolume;
            AudioMeterInformation? meter;
            try
            {
                meter = device.AudioMeterInformation;
            }
            catch (COMException)
            {
                meter = null;
            }

            return new WasapiEndpointVolume(device, volume, meter);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or ArgumentException)
        {
            device?.Dispose();
            return null;
        }
    }

    /// <inheritdoc />
    public void SetVolume(float volume) =>
        Guard(() => _volume.MasterVolumeLevelScalar = Math.Clamp(volume, 0f, 1f));

    /// <inheritdoc />
    public void SetMuted(bool muted) => Guard(() => _volume.Mute = muted);

    /// <inheritdoc />
    public float ReadPeak()
    {
        if (_meter is null || Volatile.Read(ref _disposed) != 0)
        {
            return 0;
        }

        try
        {
            return Math.Clamp(_meter.MasterPeakValue, 0f, 1f);
        }
        catch (COMException)
        {
            // The endpoint was removed; the catalog notification retires this object.
            return 0;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _volume.OnVolumeNotification -= OnNotification;
        // A removed device can fail any of these calls. Release each part independently so none is leaked.
        Release(_volume.Dispose);
        Release(() => _meter?.Dispose());
        Release(_device.Dispose);
    }

    private static void Release(Action release)
    {
        try
        {
            release();
        }
        catch (COMException)
        {
            // The endpoint is gone; the interface reference is dropped regardless.
        }
    }

    private void Guard(Action change)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            change();
        }
        catch (COMException)
        {
            // The endpoint disappeared between the user's action and the call.
        }
    }

    private void OnNotification(AudioVolumeNotificationData data)
    {
        // Raised on a Core Audio worker thread. Never call back into Core Audio here.
        if (data.EventContext != _context && Volatile.Read(ref _disposed) == 0)
        {
            Changed?.Invoke(data.MasterVolume, data.Muted);
        }
    }
}
