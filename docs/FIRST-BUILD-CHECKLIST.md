# First build and first drive: checklist

Everything in `WMT.Core`, `WMT.Ui` and the tests has run (168 tests, plus real-file tests against your INI and tune). **The MAUI app (`src/WMT.App`), Bluetooth, and the real ECU path have never been built or run.** This list is the order to find out what is wrong.

## 1. First CI run (no phone needed)
1. Push the repo to GitHub. The `core-tests` job (Ubuntu, Windows, macOS) should be green. If it is not, that is a real bug: send the log.
2. The `android` job installs the MAUI workload and builds an APK. **Expect compile errors on the first run.** About 1,300 lines of XAML and code-behind were written without a compiler. Likely places, most likely first:
   - `CurvePage`, `WizardPage`, `SettingsPage`, `NewProjectPage`, `SetupPage`: XAML/handler or property-name mismatches, a `Picker`/`Grid` API detail.
   - `PluginBleGattDevice.cs`, `BleScanner.cs`: Plugin.BLE 3.1.0 API differences.
   - `Platforms/*`: manifest permissions and Info.plist keys (Bluetooth usage text).
3. Send me the first error list. These are usually small, and fixing them is quick.
4. The `ios-compile` job only compile-checks (no signing). It needs the macOS runner.

## 2. First launch (phone or simulator)
Check in this order; stop at the first failure and tell me what you saw.
1. App opens to the Dashboard in **DEMO · SIMULATED** (amber). Start demo, gauges move. Fonts load (Inter).
2. Setup → import `mainController.ini` and `CurrentTune.msq`. Signature should read `MS3 Format 0592.13P`.
3. Tune tab: VE table shows with real numbers; −1% / +1% / Undo; **Save copy** makes a new version in Setup → Tunes.
4. Settings tab (first open parses the INI; give it a second or two on an older phone, it shows "Loading settings…"). Ignition menu should match TunerStudio's. Open Knock Sensor Settings; change a value; Review; Save as new version; the original tune is still listed.
5. Open a curve (e.g. Warm-up Enrichment): drag a point, Apply, Save.
6. Wizards: run each one, read the preview, Apply, Undo.
7. New project wizard: create one with a base `.msq`; check the Starter preview.

## 3. First time near the car (read-only)
1. Key on, engine off. Setup → choose the adapter (BLE) → Connect. Nothing is written; only `r` and `k` commands are sent.
2. The real-connection badge must say LIVE only after real data arrives. If it stays at "connecting", note whether it found the adapter, connected, or got no reply.
3. Read tune from ECU. **Unverified assumptions here:** the page CRC is CRC-32 and the reply is big-endian; BLE read speed (21 × 1024 bytes). The app refuses a page whose CRC does not match, so a wrong assumption shows up as a clean refusal, not bad data. Send me the message.
4. Compare the tune it read to your TunerStudio `CurrentTune.msq`; the Compare button lists any differences.
5. Log a drive; open the `.msl` in TunerStudio / MegaLogViewer. **Unverified:** TunerStudio accepting our `.msl` exactly.

## Things that are deliberately not built
- Any ECU **write or burn** (no tune is ever sent to the car).
- Test tools (injector, spark, idle), the trigger wizard, and sensor-table calibration.
- Live auto-tune. Offline VE analysis from logs is built and only proposes changes.

## What to send back
First-CI error list; the exact text of any message in the app; which step above failed; adapter model once chosen.
