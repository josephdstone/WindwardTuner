# Design tokens (mirror of src/WMT.Ui/Theme.cs; keep in sync)

## Night (default)
| Token | Hex | Use |
|---|---|---|
| Bg0 | #090C12 | page background |
| Bg1 | #111723 | cards/tiles |
| Bg2 | #1A2232 | raised/inactive controls |
| Stroke | #263148 | hairlines |
| Text | #F3F6FB | primary numbers |
| TextDim | #98A4BA | labels |
| TextFaint | #5F6B82 | missing data, ticks |
| Accent | #4CC9F0 | primary action, gauge gradient start |
| AccentDeep | #3B82F6 | gauge gradient end |
| Ok | #3DDC97 | healthy |
| Warn | #FFB547 | caution |
| Danger | #FF5470 | redline/alarm |
| Demo | #FFD166 | simulated-data badge |

## Daylight (high contrast)
Bg0 #EEF1F6, Bg1 #FFFFFF, Bg2 #E4E9F1, Stroke #C5CEDD, Text #0B1220, TextDim #44516A, Accent #07709F, Ok #0B7A50, Warn #B45F00, Danger #C4122F, Demo #8A5A00.

## Type
Inter Regular/Medium/Bold (OFL, bundled in `src/WMT.App/Resources/Fonts`), aliases InterRegular/InterMedium/InterBold. Numbers are the largest element; tabular figures preferred.

## Shape
Cards radius ~20, buttons radius 16 and ≥ 52 high. Content max width: landscape 1280, portrait 760, centred.
