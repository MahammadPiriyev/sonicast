# Calibration guide

Sonicast can see how much audio is queued in software and what Windows reports for each output stream. It cannot see the Bluetooth codec and radio delay, the device's own processing, or the sound travelling through the air. Calibration fills that gap with a value you measure yourself. Sonicast never uses a microphone.

## What is stored

A profile is a local file under `%LOCALAPPDATA%\Sonicast\calibration`. For each endpoint it holds a hash of the endpoint ID, the mix format and transport at calibration time, a timestamp, and:

| Field | Option | Meaning |
|---|---|---|
| Added delay | `--delay-ms` | Extra delay on top of automatic alignment (a fine trim). |
| Output latency | `--output-latency-ms` (0–1000) | Absolute delay after the OS stream: transport, codec, device and air. Used by automatic alignment and the A/V offset. |
| Evidence | `--output-latency-kind measured\|estimated` | `measured` only for a physical measurement; shown as Calibrated. Anything else stays Estimated. |
| Uncertainty | `--uncertainty-ms` | Your error bound, shown with the value. |

A profile stops applying when the format or transport changes, or after 30 days. Recheck after reconnecting a device or changing codec.

## Measure

1. Put the outputs side by side, at the same distance from a phone.
2. Record slow-motion video (240 fps is about 4.2 ms per frame), or use a recorder with one microphone per output.
3. Play short bursts at low volume, at least 10 times:
   ```powershell
   dotnet $cli start --source tone --targets $aux $bt --sync --amplitude 0.03 --duration 0.2
   ```
4. Find each output's onset and take the median offset of the later output. Note the spread as the uncertainty.

For A/V offset, film the screen and the outputs together while a flash-and-click sync video plays.

## Store and use

```powershell
dotnet $cli calibrate set --profile pair --endpoint $bt --delay-ms 0 --output-latency-ms 180 --output-latency-kind measured --uncertainty-ms 5
dotnet $cli calibrate list --profile pair
dotnet $cli start --source endpoint:$src --targets $aux $bt --sync --profile pair
dotnet $cli calibrate reset --profile pair --endpoint $bt
```

180 ms is a syntax example, not a value for any device. An explicit `--delay <e>=<ms>` overrides the stored added delay for that run.

## Read the stats

Each endpoint prints its latency stages with labels: **Measured** (observed in software at runtime), **Estimated** (nominal or OS-reported), **Calibrated** (a stored physical measurement), **Unobservable** (no value). The total is the sum of known stages, not the acoustic latency, unless every unknown stage is calibrated. Re-measure with the phone method to verify the result.
