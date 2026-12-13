# Sonicast

**One stream. Multiple devices.**

Sonicast plays your PC's sound on several devices at once, for example your speakers and a pair of Bluetooth headphones. It runs entirely on your computer: no account, no cloud, no telemetry and no drivers to install.

![Sonicast main window](docs/images/sonicast.png)

> Sonicast is in **Beta**. It works on the setups we have tried, but not every kind of device has been tested yet. See [Known limitations](#known-limitations).

## Requirements

- Windows 11, 64-bit (x64). Windows 10 is not supported.
- Two or more audio outputs that Windows lists separately.

You do not need to install .NET or anything else. Arm-based PCs have not been tested.

## Download and install

Get Sonicast from the [Releases page](https://github.com/MahammadPiriyev/sonicast/releases).

| File | Use it when |
|---|---|
| `Sonicast-Setup-<version>-x64.exe` | You want a normal installation with a Start Menu shortcut. No administrator password is needed. |
| `Sonicast-<version>-win-x64-portable.zip` | You want to run it from a folder without installing. Unzip it and start `Sonicast.exe`. |
| `SHA256SUMS.txt` | To check that your download is intact. |

### Windows SmartScreen

Sonicast Beta is not code-signed, so Windows may show **"Windows protected your PC"** when you start the installer. Before you decide to run it:

1. Make sure you downloaded it from the Releases page above.
2. Check the file against `SHA256SUMS.txt`. In PowerShell:

   ```powershell
   Get-FileHash .\Sonicast-Setup-0.1.0-beta.1-x64.exe -Algorithm SHA256
   ```

If both are right and you choose to continue, select **More info**, then **Run anyway**. If the checksum differs, delete the file.

### Update and uninstall

- **Update:** run the newer installer. It installs over the old version and keeps your settings.
- **Uninstall:** close Sonicast, then open **Settings > Apps > Installed apps**, find Sonicast and choose **Uninstall**. Your settings and calibration profiles stay in `%LOCALAPPDATA%\Sonicast`; delete that folder if you do not want them.

## Quick start

1. **Connect.** Pair or plug in your devices in Windows as usual.
2. **Select.** Open Sonicast and switch on each device you want to add.
3. **Listen.** Play anything on your PC. It now comes out of every selected device.

The device that Windows is set to use (the *default* device) already plays on its own, so Sonicast shows it as **Windows default, plays directly**. Switch on the *other* devices.

Each device has its own volume and mute. The **Master** level at the bottom changes what Sonicast sends to all added devices. Use **Listening to** to send only one app instead of all system audio.

![Sonicast settings](docs/images/sonicast-settings.png)

In Settings you can choose the Light or Dark appearance, keep Sonicast running in the tray when you close the window, and control automatic reconnection.

## Supported audio devices

Sonicast works with outputs that Windows lists separately: Bluetooth, wired (3.5 mm), USB, HDMI or DisplayPort, and built-in speakers.

- Bluetooth and wired outputs have been tried together.
- USB and HDMI outputs have not been tested yet.
- Using two or more Bluetooth devices at the same time has not been verified. It depends on your Bluetooth adapter and drivers.
- Two pairs of headphones on a splitter cable count as one device.

## Bluetooth delay

Bluetooth devices play later than wired ones. This delay comes from the device and from Windows, and no software can remove it.

- Sonicast adjusts timing automatically between the devices it sends audio to. If one still sounds early, open **Settings > Advanced** and add a delay to that device.
- Sonicast cannot delay the Windows default device, because that device plays directly.
- When watching video over Bluetooth, sound may trail the picture. Sonicast does not correct this in your browser or video player.

## Troubleshooting

| Problem | What to try |
|---|---|
| A device is missing | Check that Windows shows it under **Settings > System > Sound**, and that it is not disabled there. |
| I cannot switch on a device | It is probably the Windows default, which plays on its own. To have Sonicast send audio to it, choose another default device in Windows. |
| No sound from an added device | Check that something is playing, the device row is switched on and not muted, and **Master** is above zero. |
| Devices sound out of step | See [Bluetooth delay](#bluetooth-delay). |
| Bluetooth headphones suddenly sound muffled | Another app may be using their microphone, which puts them in call mode. Close that app or choose a different microphone for it. |
| Audio stutters | Keep Bluetooth devices charged and close to the PC, and close heavy programs. |
| Sonicast does not open | It may already be running. Look for its icon near the clock and click it. |

If the problem remains, [open an issue](https://github.com/MahammadPiriyev/sonicast/issues) and include your Windows version, the kind of devices you used and what you did. Leave out anything personal, such as a device name that contains your own name.

## Known limitations

- Not code-signed yet (see [Windows SmartScreen](#windows-smartscreen)).
- No automatic updates. Check the Releases page for new versions.
- The timing between devices has not been measured with acoustic equipment.
- Long sessions, sleep and wake, and USB and HDMI devices need more real-world testing.
- Surround sound is played as stereo.

## Privacy

- Sonicast makes no network connections and collects no data.
- Audio is processed in memory to send it to your devices. It is never recorded or saved.
- Sonicast does not use your microphone.
- Your settings, including the names of devices you selected, and your calibration profiles are stored only on your PC in `%LOCALAPPDATA%\Sonicast`.

## License

Sonicast is open source under the [MIT License](LICENSE). It includes components listed in [Third-party notices](THIRD-PARTY-NOTICES.md).

## For developers

See [Building Sonicast](docs/BUILDING.md), [Architecture](docs/ARCHITECTURE.md) and the [Roadmap](docs/ROADMAP.md). Linux and macOS versions are planned after the Windows Beta.
