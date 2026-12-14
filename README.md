# Windward Motorsports Tuner (WMT) 0.1.0

MS3 / MS3 Pro (firmware 1.6.1, signature `MS3 Format 0592.13P`) monitor + logger. **Read-only: no write/burn commands exist in this code.**

```
src/WMT.Core   pure C# (net8.0): INI preprocessor/parser, expression evaluator, channel decoder,
               MS3 'r' protocol session, validator, CSV logger, MSQ reader.   <- built + tested
src/WMT.Transports.Serial  desktop USB-serial / Bluetooth-COM transport (Windows, macOS)
src/WMT.App    .NET MAUI shell (Android, iOS, + MacCatalyst/Windows targets) (Android/iOS), TCP + BLE UART (iOS/Android) + Android classic SPP transports.       <- NOT built yet
tests/         xUnit, incl. a test-only fake ECU and tests against your real INI/MSQ
```

Test: `WMT_INI=/path/mainController.ini WMT_MSQ=/path/CurrentTune.msq dotnet test`

Design rules: the INI is the source of truth for offsets/scales (nothing hard-coded); wrong signature or
unsupported firmware is refused; undecodable channels are blank/"—", never 0; implausible values are flagged.
The INI is imported at runtime (it is licensed for genuine MS3 use) and not bundled in the store build.

Roadmap: platform transports (Android Bluetooth SPP/USB-serial, iOS BLE/MFi) → on-ECU validation drive →
tune viewer (pages/tables from MSQ) → table editing with burn, only after read-path validation.

## Testing without hardware
`dotnet test` runs 43 tests (two only do work when WMT_INI/WMT_MSQ point at your files): decoder, protocol, BLE profile detection + MTU framing over a
mocked radio, reconnect/fatal-error behaviour, and full controller runs on real temp files. `tests/.../FakeEcu.cs`
holds the test-only ECU/BLE simulators. The app has no accounts, servers or analytics; everything is local.
`PluginBleGattDevice`, `BluetoothSppTransport` and the MAUI pages are the only code not covered by tests.

## Performance (measured, this dev box; INI = your MS3 1.6.1 file)
| | before | after |
|---|---|---|
| INI load | 24 ms, 12.2 MB | 7 ms, 5.6 MB |
| decode + validate + log row, per sample | 27 us, 8.1 KB alloc | ~30 us, 6.1 KB alloc |
| log flushes | every row | ~1/second (and on stop) |
| bytes polled per sample (Essential log) | 512 (full block) | 89 wired / 170 BLE (2 requests) |

A sample costs ~0.05% of one core at 20 samples/s, so the link, not the CPU, sets the refresh rate. Release builds trim,
use invariant globalization and (Android) AOT. UI refresh is capped (`SampleThrottle`, ~10 Hz).
Desktop connect strings: `com:COM3@115200`, `serial:/dev/tty.usbserial-1410`. BLE on Windows/macOS is untested.

## Demo mode
Tap **Try demo** (or enter `demo` as the target): a simulated MS3 speaks the real protocol through the real session,
decoder, validator, logger and UI - a repeating 60 s drive with warm-up. No INI, tune, adapter or permissions needed
(it uses your INI if imported, else a small built-in definition). Everything is labelled DEMO: yellow banner, state text,
and logs are written as `demo-*.csv`. Demo output is synthetic and must never be used as a connection test.

## Tuning (offline, read-only on the ECU)

- **Logs**: `LogFormat.Msl` writes TunerStudio/MegaLogViewer-style tab-separated logs (preamble, labels, units). The layout follows TunerStudio logs from memory and has not been byte-compared or opened in MegaLogViewer yet; CSV remains the default for tests.
- **Tune editor**: `TableDefinitions` reads every table from the INI's `[TableEditor]`; `TuneFile` loads the `.msq`; `TableEditor` does set/add/scale/smooth with limits, undo/redo and a diff. Saving always writes a NEW file and refuses to overwrite the original.
- **VE analysis** (`VeAnalyzer`): filters cold/transient/fuel-cut samples, compensates wideband lag and EGO correction, spreads each sample over four cells, caps one pass at ±15 % and grades confidence. It proposes; you review and apply.
- **Not built**: writing to the ECU, burning, live auto-tune. These stay off until the read path is proven on a real car.
- Preview: `bash .claude/skills/wmt-ui-design/scripts/render.sh` also renders `table-*.png`.

## Getting the app onto your phone

The authoring sandbox cannot build MAUI, so the build happens in CI:
1. Put this folder in a GitHub repository and push. The `android` job in `.github/workflows/ci.yml` builds `wmt-android-apk`.
2. Download the artifact, copy the `.apk` to an Android phone, open it and allow "install unknown apps". (Each CI run uses a new throwaway signing key, so uninstall the old build first, or add your own keystore as a secret.)
3. iPhone: CI only compile-checks the iOS target (the `ios-compile` job). Installing on a real iPhone needs a Mac with Xcode and an Apple ID: `dotnet build src/WMT.App -f net8.0-ios -c Debug -p:RuntimeIdentifier=ios-arm64 -t:Run` with the phone plugged in and Developer Mode on. A free Apple ID installs expire after 7 days; a paid developer account ($99/yr) allows TestFlight and the App Store. Plugin.BLE works on iOS; classic Bluetooth serial adapters do NOT, so buy a BLE adapter (e.g. one with a Nordic UART or HM-10 style service).
4. In the app: Setup → import your INI (and tune), Scan for Bluetooth adapters, pick yours. Try "Try demo" first to confirm the screens work.

First drive checklist: car parked, engine off, key on. Connect and confirm RPM 0, battery about 12 V, coolant plausible, AFR "NO DATA" until the wideband is warm. Only then start the engine. If the first CI build fails to compile, send the error log: the app layer has never been compiled.

### iPhone from a Mac (short version)
1. `bash scripts/mac-setup.sh` (installs the MAUI iOS workload, runs the tests, compile-checks iOS).
2. Sign in to Xcode with your Apple ID, plug in the iPhone, enable Developer Mode, trust the computer.
3. `WMT_BUNDLE_ID=com.yourname.windwardtuner bash scripts/mac-run-on-iphone.sh`. The bundle ID must be unique to you. On the phone: Settings > General > VPN & Device Management > trust your developer certificate.
The device-install script has never been run; if it fails, send me the output.

## Reading and managing tunes

- **Tune read** (`EcuController.ReadTuneAsync`, Setup > Tunes > Read tune from ECU): connects, checks signature and firmware, reads all 21 configuration pages with the INI's own read command in 256-byte chunks, and compares each page's CRC-32 with the ECU's checksum command (a damaged page is re-read once, then refused). Decoded with the INI's memory map (`ConstantsDefinition`, `TuneCodec`) and saved as a TunerStudio-style `.msq`. Only `r` and `k` (read, checksum) commands are ever sent; tests assert nothing else leaves the app.
- **Decoder validation**: your real tune is laid out into ECU memory using the INI's rules, served by a fake ECU, read back through the whole pipeline and compared: all 2,386 settings that exist in both the INI and your `.msq` match exactly. 58 settings whose scale depends on other settings are reported as unresolved, not guessed.
- **Not verified on a car**: the checksum byte order and algorithm (CRC-32, big-endian reply is assumed), read speed and reliability over a real BLE adapter, and TunerStudio opening our `.msq` output. Pages that fail the checksum are refused rather than saved.
- **Tune library** (`TuneLibrary`): every imported, ECU-read and edited tune is kept per vehicle; one is "current". Switching is refused if its firmware doesn't match the vehicle's INI. Any tune can be compared with the current one, setting by setting.

## Creating a project from scratch

**Setup → New** asks about the car (make/model, cylinders, engine size, aspiration, injector size, fuel, redline) and creates the project.

An MS3 tune cannot be made from nothing: the INI has no `[Defaults]` section, so every table has to come from a real tune. A new project therefore starts from one of:

- no tune yet (add one later by import or by reading the ECU),
- a base `.msq` you import, or
- a copy of another project's INI and tune.

If a base tune is present, the app previews the exact changes (before → after) to a short fixed list of settings (`nCylinders`, `nInjectors`, `twoStroke`, `engineType`, `stoich`, `reqFuel`) and applies them as a new **Starter** version only if you confirm. Tables are never touched. `reqFuel` is calculated from first principles and is approximate. Verify the whole tune before starting the engine. Nothing is written to the ECU.

## Settings screen

The **Settings** tab shows the same menus and dialogs TunerStudio does (Fuel, Ignition, Startup/Idle, Boost, CAN and so on), built from the project's own INI with values from its current tune. Settings that do not apply to the tune (for example knock options when knock is off) are hidden or greyed out using the INI's own conditions. Tap a value to change it: numbers are checked against the INI's limits and options come from its list. Changes stay in memory (with undo and a review list) until you choose **Save as new version**, which adds an "Edited" tune to the project's history and never alters the imported file. Unsaved edits are dropped if you switch project. Nothing is sent to the ECU and command buttons stay disabled. Table entries live in the Tune tab. Curve entries (the INI's 2D curves, e.g. cranking taper, temperature adjustments) open a curve editor: drag a point or type exact values, limited to the INI's ranges; **Apply** adds the changes to the unsaved list. Settings has a **Wizards** button with five guided changes: *Cranking and afterstart* (cranking fuel, afterstart extra fuel and its duration, blended cold to warm over the INI's coolant points; primary fuel set only), *Warm-up enrichment* (richness when cold, where it ends and the shape, over the tune's own temperature points, ending at 100 %), *Accel enrichment strength* (scales the enrichment side of your current accel curve, keeping its shape), *Engine basics* (cylinders, stoich, required fuel from your engine, injectors and fuel) and *Rev limiter* (hard limit and fuel cut, spark cut or progressive retard). A wizard shows every before → after with the reason, changes only its named settings, and adds them to the unsaved list (undoable). Not built, on purpose: the trigger wizard, sensor-table calibration and the injector/spark/idle test tools, because they write to the ECU or its flash and this app does not write to the ECU yet.
#   W i n d w a r d T u n e r  
 