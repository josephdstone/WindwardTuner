# Windward Motorsports Tuner (WMT)

MS3 / MS3 Pro (firmware 1.6.1, signature `MS3 Format 0592.13P`) monitor, cluster, logger and **offline** tuner. **Read-only on the ECU: only `r` and `k` commands exist.**

```
src/WMT.Core              pure C# engine: INI, protocol, decode, logs, tune files, VE workshop
src/WMT.Ui                MAUI Graphics scenes (phone dashboard)
src/WMT.ClusterUi         SkiaSharp cluster + VE table painters (7" / 10" / desktop)
src/WMT.Cluster           Avalonia app: Raspberry Pi DRM/KMS or X11/Wayland, plus Windows/macOS/Linux pit laptops
src/WMT.Transports.Serial USB-serial / Bluetooth-COM (`/dev/ttyUSB*`, `/dev/ttyACM*`, `COM*`)
src/WMT.App               .NET MAUI phone shell (Android, iOS, MacCatalyst, Windows)
tests/                    xUnit, fake ECU, layout and VE-engine tests
```

## Test

```
dotnet test tests/WMT.Core.Tests -c Release
```

177 tests (the original suite plus cluster layout, validator-to-alert wiring, and the VE engine). Two real-file tests run only when `WMT_INI` and `WMT_MSQ` point at your files.

## Raspberry Pi cluster (primary in-car screen)

Design targets: 7" 1024×600 and 800×480, 10" 1280×800 and 1280×720, landscape touch. Night and Daylight themes.

```
bash scripts/pi-run.sh              # desktop if DISPLAY/WAYLAND is set, otherwise DRM kiosk
bash scripts/pi-run.sh --drm        # instant-boot DRM/KMS via Avalonia.LinuxFramebuffer
bash scripts/pi-run.sh --fbdev      # legacy /dev/fb0
```

The Pi app talks to `WMT.Core` in-process (no IPC). Serial targets: `serial:/dev/ttyUSB0`, `serial:/dev/ttyACM0`. Demo: `demo`.

CI publishes `wmt-cluster-linux-arm64`.

## Cluster v2

- **Drive**: full-screen, 16-segment shift bar, RPM hero, AFR vs target, six configurable slots (MAP, coolant, oil, fuel, MAT, battery by default). Missing channels show `—`.
- **Pit**: compact cluster + live VE cursor + 30 s RPM/AFR-error trace on true sample timestamps.
- Alerts are full words: `REDLINE`, `LEAN`, `HOT`, `LOW OIL`, `LOW FUEL`, `KNOCK`, `VOLT`, `SENSOR`, `LINK LOST / RECONNECTING`, `DEMO · SIMULATED`.

Preview PNGs: `dotnet run --project src/WMT.Cluster -- --preview preview`

## Guided VE workshop

`VeTuneEngine` filters cold / cranking / transient / WUE / accel / ASE / fuel cut / EGO saturated / high duty, reports a reject histogram, grades confidence from weight, occupancy, stddev and neighbour agreement, and caps a pass at ±15%. The workshop never bulk-applies: accept cells, review, save a **new** `.msq`. Originals are never overwritten. Nothing is written to the ECU.

## Safety

Wrong signature or firmware is refused. Undecodable channels stay blank. Demo is labelled. Tune read uses page CRC. Writes and burn stay unbuilt.

## Phone app

MAUI remains for Android/iOS. `TunePage` now uses the vehicle oxygen mode and `AppModel.Celsius`. First MAUI compile still happens in CI.

## Demo

`demo` runs `DemoEcuTransport` through the real session, decoder, validator and logger. Logs are `demo-*.csv` / `.msl`. Never treat demo as a connection test.
