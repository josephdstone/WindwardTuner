using Microsoft.Maui.Graphics;

namespace WMT.Ui;

/// <summary>Design tokens. Mirrors .claude/skills/wmt-ui-design/references/design-tokens.md - change both together.</summary>
public sealed class Theme
{
    public required Color Bg0, Bg1, Bg2, Stroke, Text, TextDim, TextFaint, Accent, AccentDeep, Ok, Warn, Danger, Demo;
    public required bool IsDark;

    public static Font Regular { get; private set; } = new("Inter", 400, FontStyleType.Normal);
    public static Font Medium { get; private set; } = new("Inter", 500, FontStyleType.Normal);
    public static Font Bold { get; private set; } = new("Inter", 700, FontStyleType.Normal);

    /// <summary>
    /// Platform canvases resolve fonts by registered name, and some ignore weight. The app registers one alias per weight
    /// (e.g. "InterBold") and calls this once at startup. Always use named fonts: unnamed defaults can throw inside Maui Graphics.
    /// </summary>
    public static void ConfigureFonts(string regular, string medium, string bold)
    {
        Regular = new Font(regular, 400, FontStyleType.Normal);
        Medium = new Font(medium, 500, FontStyleType.Normal);
        Bold = new Font(bold, 700, FontStyleType.Normal);
    }

    static Color C(string hex) => Color.FromArgb(hex);

    /// <summary>Default: night/garage. Near-black with a cool tint, so bright readouts pop without glaring at night.</summary>
    public static Theme Dark { get; } = new()
    {
        IsDark = true,
        Bg0 = C("#090C12"), Bg1 = C("#111723"), Bg2 = C("#1A2232"), Stroke = C("#263148"),
        Text = C("#F3F6FB"), TextDim = C("#98A4BA"), TextFaint = C("#5F6B82"),
        Accent = C("#4CC9F0"), AccentDeep = C("#3B82F6"), Ok = C("#3DDC97"), Warn = C("#FFB547"), Danger = C("#FF5470"), Demo = C("#FFD166")
    };

    /// <summary>Daylight: high-contrast light theme for direct sun (cabin glare). Text/background contrast >= 7:1.</summary>
    public static Theme Daylight { get; } = new()
    {
        IsDark = false,
        Bg0 = C("#EEF1F6"), Bg1 = C("#FFFFFF"), Bg2 = C("#E4E9F1"), Stroke = C("#C5CEDD"),
        Text = C("#0B1220"), TextDim = C("#44516A"), TextFaint = C("#7C879C"),
        Accent = C("#07709F"), AccentDeep = C("#1D4ED8"), Ok = C("#0B7A50"), Warn = C("#B45F00"), Danger = C("#C4122F"), Demo = C("#8A5A00")
    };

    public Color For(WMT.Core.Ui.Severity s) => s switch { WMT.Core.Ui.Severity.Danger => Danger, WMT.Core.Ui.Severity.Warn => Warn, _ => Accent };

    public static Color Lerp(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0, 1);
        return new Color(a.Red + (b.Red - a.Red) * t, a.Green + (b.Green - a.Green) * t, a.Blue + (b.Blue - a.Blue) * t, a.Alpha + (b.Alpha - a.Alpha) * t);
    }
}
