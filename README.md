# Sonicast

**One stream. Multiple devices.**

Sonicast plays your PC's sound on several devices at once, for example your speakers and a pair of Bluetooth headphones. It runs entirely on your computer: no account, no cloud, no telemetry and no drivers to install.

**[Download for Windows](https://github.com/MahammadPiriyev/sonicast/releases/latest)**

<p align="center">
  <img src="docs/images/sonicast-demo.gif" width="720" alt="Sonicast demo: system audio is sent to Bluetooth headphones, speakers and wired headphones">
</p>

> Sonicast is an early release. It works on the setups we have tried, but not every kind of device has been tested yet. See [Known limitations](#known-limitations).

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

Sonicast is not code-signed, so Windows may show **"Windows protected your PC"** when you start the installer. Before you decide to run it:

1. Make sure you downloaded it from the Releases page above.
2. Check the file against `SHA256SUMS.txt`. In PowerShell:

   ```powershell
   Get-FileHash .\Sonicast-Setup-0.1.0-x64.exe -Algorithm SHA256
   ```

If both are right and you choose to continue, select **More info**, then **Run anyway**. If the checksum differs, delete the file.

### Update and uninstall

- **Update:** run the newer installer. It installs over the old version and keeps your settings.
- **Uninstall:** close Sonicast, then open **Settings > Apps > Installed apps**, find Sonicast and choose **Uninstall**. Your settings and calibration profiles stay in `%LOCALAPPDATA%\Sonicast`; delete that folder if you do not want them.

## Quick start

1. **Connect.** Pair or plug in your devices in Windows as usual.
2. **Select.** Open Sonicast and turn on the switch next to each device you want to add. Sound starts on it right away.
3. **Listen.** Play anything on your PC.

To stop, turn the switches off or press the button in the bottom left. Press it again to start on the devices you used last; the line next to it names them.

## What you see

<p align="center">
  <img src="docs/images/sonicast.png" width="560" alt="Sonicast main window: AirPods as the Windows default, speakers ready to be added and a headset that is not connected">
</p>

| On screen | What it means |
|---|---|
| **Windows default, plays directly** | The device Windows is set to use. It already plays on its own, so it has no switch. Add your *other* devices. |
| A switch | Turns Sonicast's sound on or off for that device. |
| Slider and speaker icon | The volume and mute of that device. |
| **Not connected** | A device Sonicast knows that is not available right now. |
| **Master** | The level Sonicast sends to all added devices. |
| **Listening to** | All system audio, or only one app. |

In this picture, the AirPods are the Windows default and the speakers can be added next to them.

### Devices that are not connected yet

Devices you have used stay in the list. If the ones you selected are not connected, you can still press Start: Sonicast waits for them.

<p align="center">
  <img src="docs/images/sonicast-waiting.png" width="460" alt="Speakers as the Windows default and two headphones that are not connected">
</p>

### Settings

Choose the System, Light or Dark appearance, keep Sonicast in the tray when you close the window, and control automatic reconnection. **Advanced** holds sync, delays, calibration and diagnostics.

<p align="center">
  <img src="docs/images/sonicast-settings.png" width="460" alt="Sonicast settings panel">
</p>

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
| No sound from an added device | Check that something is playing, the device's switch is on and it is not muted, and **Master** is above zero. |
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

See [Building Sonicast](docs/BUILDING.md), [Architecture](docs/ARCHITECTURE.md) and the [Roadmap](docs/ROADMAP.md). Linux and macOS versions are planned after the Windows release.
