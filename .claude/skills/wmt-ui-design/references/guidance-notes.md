# Guidance notes (dated research log)

## 2026-12-14 — first pass
Searched Apple, Material and Windows guidance. Findings and limits:
- Apple Liquid Glass / HIG materials: official docs found; takeaway is to use glass sparingly for navigation chrome and give custom elements their own accessibility fallbacks (reduced transparency, increased contrast). A possible newer iOS revision was hinted at but not confirmed.
- Material 3 Expressive: search results were mostly Wear OS pages, so the phone-specific latest guidance was NOT confirmed.
- Windows Fluent: Segoe UI Variable, Mica/Acrylic guidance found.
Re-check all three at the start of each UI task and append dated notes with source URLs below.

## 2026-12-22 — Pi cluster redo
- Apple HIG Materials (Liquid Glass), updated 30 Sep 2026: https://developer.apple.com/design/human-interface-guidelines/materials — glass stays on navigation chrome, never behind live numbers.
- Material 3 Expressive usability: https://m3.material.io/foundations/usability/applying-m-3-expressive — one hero, scale and placement, avoid many equal tiles.
- Windows Fluent typography / Mica: https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/typography and https://learn.microsoft.com/en-us/windows/apps/design/style/mica — chrome only.
- Avalonia embedded Linux DRM: https://docs.avaloniaui.net/docs/platform-specific-guides/embedded-linux — prefer DRM/KMS over fbdev for tear-free kiosk.

## 2026-12-22 — Grok evaluator and trigger logger
- Apple HIG Materials: https://developer.apple.com/design/human-interface-guidelines/materials — Liquid Glass stays on navigation chrome; Grok review and logger plots use solid cards.
- Material 3 Expressive usability: https://m3.material.io/foundations/usability/applying-m-3-expressive — one primary action (Evaluate / Start capture), status as words plus colour (`SYNC LOSS`, `DEMO · SIMULATED`, `GROK REVIEW`).
- Windows Fluent typography / Mica: https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/typography and https://learn.microsoft.com/en-us/windows/apps/design/style/mica — optional chrome only; logger and workshop stay opaque for sunlight readability.
- Touch targets stay ≥ 48 dp on 7"/10" Pi layouts.

## 2026-12-22 — Grok Test / Evaluate feedback
- Apple HIG Feedback: https://developer.apple.com/design/human-interface-guidelines/feedback — show progress immediately and keep a persistent success or failure result.
- Material 3 progress indicators: https://m3.material.io/components/progress-indicators/overview — busy state on the action itself (`Testing Grok…` / `Evaluating with Grok…`).
- Windows Fluent: https://learn.microsoft.com/en-us/windows/apps/design/controls/dialogs-and-flyouts/ — status stays next to the control that started the work; errors use words plus colour.

## 2026-12-22 — Grok mock vs ECU Demo toggles
- Apple HIG Toggles: https://developer.apple.com/design/human-interface-guidelines/toggles — a toggle always shows opposing states; do not rely on colour alone.
- Material 3 Switch: https://m3.material.io/components/switch/guidelines — standalone on/off settings take effect immediately, with a short label.
- Windows Fluent ToggleSwitch: https://learn.microsoft.com/en-us/windows/apps/design/controls/toggles (updated 2026-02-25) — use a switch, not a checkbox, when the change is immediate. Check boxes: https://learn.microsoft.com/en-us/windows/apps/design/controls/checkbox (updated 2026-09-19).
- Grok mock ON/OFF is labelled in words (`GROK MOCK ON` / `GROK MOCK OFF`) plus colour. ECU Demo remains a separate start/stop control.
