---
name: wmt-ui-design
description: Design rules and workflow for every screen, gauge, tile, colour, font or layout in the Windward Motorsports Tuner (WMT) MAUI app. Use whenever the user asks for UI, "make it prettier", a new page, a theme change, a gauge, a chart, spacing, accessibility, or anything that should "look better than TunerStudio" — even if they never say "design". Forces a check of CURRENT Apple HIG, Material 3 and Windows Fluent guidance, enforces the project's design tokens, accessibility and old-device performance rules, and requires rendering PNG previews and actually looking at them before calling UI work done.
---

# WMT UI design

The goal: a dashboard a driver can read in half a second, that looks modern on a 2018 phone and a 4K desktop alike, and is clearly better than TunerStudio (dense grids of tiny grey widgets).

## Workflow (do these in order)

1. **Check current platform guidance.** Design guidance moves yearly, so do not rely on memory. WebSearch for the latest Apple Human Interface Guidelines (Liquid Glass, materials), Material 3 / Material 3 Expressive, and Windows Fluent (Segoe UI Variable, Mica/Acrylic). Prefer official pages (developer.apple.com/design, m3.material.io, learn.microsoft.com/windows/apps/design). Skim `references/guidance-notes.md` for what was found last time and its date, then record anything new there with the date and URL. If search is unavailable or thin, say so in your reply; never claim "latest" without a source.
2. **Use the tokens.** Colours, fonts and radii live in `src/WMT.Ui/Theme.cs` (mirrored in `references/design-tokens.md`, and in `App.xaml` for native controls). Never hard-code a hex value in a scene or page. New colour needed? Add a token to both themes (Night and Daylight) and keep the mirror files in sync.
3. **Build** following the rules below.
4. **Render and look.** Run `bash .claude/skills/wmt-ui-design/scripts/render.sh` (wraps `dotnet run --project tools/WMT.Preview`), then open several PNGs from `preview/` with the Read tool: phone-portrait, phone-landscape, small-phone, tablet-landscape, warnings-portrait, no-data, phone-portrait-daylight. Look for clipped or missing text, overlaps, uneven spacing, stretched tiles, low contrast. Fix and re-render. Do not report UI work as done from unit tests alone; the tests catch blank or unreadable output but not "ugly".
5. **Run `dotnet test`.** Layout, contrast (WCAG ≥ 4.5:1 for text) and frame-time tests must pass.
6. **Be honest about what is unverified.** The container cannot build MAUI. The `GraphicsView` scene is verified by PNG rendering; XAML pages, native controls, fonts on device, safe areas and platform glass effects are not.

## Design rules

**Glanceable.** One hero (RPM), then the four numbers that matter (AFR, MAP, coolant, battery) large; secondary values smaller. Value size dominates label size. Max ~7 numbers on the main screen. No decoration that competes with data. Landscape and tablets add a trace card instead of more numbers.

**Status is never colour only.** Every warning has a word badge (REDLINE, LEAN, HOT, LOW, NO DATA, DEMO · SIMULATED) plus colour. Missing data shows "—" dimmed, never 0.

**Demo is unmistakable.** Simulated data always carries the amber DEMO badge. It must never look like a live connection.

**Accessibility.** Text contrast ≥ 4.5:1 in both themes (tests enforce it). Provide the Daylight high-contrast theme. Canvas content is invisible to screen readers, so expose `DashboardState.Summary` via `SemanticProperties.Description` (update ≤ once a second). Touch targets ≥ 48 dp. Respect OS font scale for native controls. Avoid motion that cannot be turned off; the gauge animates by data only.

**Platform feel without forking the design.** Keep one custom-drawn dashboard so it is identical everywhere. Use native chrome (tab bar, pickers, file picker, safe areas) so it feels at home. Apple's Liquid Glass and Material expressive effects: use sparingly for chrome only, never behind live numbers, and give any custom translucent element its own solid fallback. Windows: Segoe UI Variable/Mica are optional polish; Inter is the shared face.

**Old-device performance.** One `GraphicsView` for the dashboard, not dozens of views. Cache text measurements. Redraw ≤ ~10 Hz through `SampleThrottle` (logging still sees every sample). No allocations per frame in hot paths where avoidable. Frame budget test: < 80 ms in software raster.

## Microsoft.Maui.Graphics gotchas (learned the hard way)

- `DrawString` silently drops text whose line height exceeds the box height, and wraps per character when the box is narrower than the text. Use `DashboardScene.Text()`, which widens/heightens the box and uses `TextFlow.OverflowBounds`.
- Mixing unnamed `Font.Default` with named fonts throws a `NullReferenceException` in `Font.Equals`. Use named fonts only (`Theme.Regular/Medium/Bold`).
- Skia software raster is much slower than device GPUs; use the preview time as a worst case.

## Files

- `references/design-tokens.md` — palette, type, spacing, radii.
- `references/guidance-notes.md` — dated research notes and sources; append, don't overwrite.
- `scripts/render.sh` — render previews.
