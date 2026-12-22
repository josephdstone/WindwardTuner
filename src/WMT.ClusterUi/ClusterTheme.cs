using SkiaSharp;

namespace WMT.ClusterUi;

/// <summary>Night / Daylight tokens shared with WMT.Ui. Never hard-code a hex in a painter.</summary>
public sealed class ClusterTheme
{
    public required SKColor Bg0, Bg1, Bg2, Stroke, Text, TextDim, TextFaint, Accent, AccentDeep, Ok, Warn, Danger, Demo;
    public required bool IsDark;

    public static ClusterTheme Night { get; } = new()
    {
        IsDark = true,
        Bg0 = SKColor.Parse("#090C12"), Bg1 = SKColor.Parse("#111723"), Bg2 = SKColor.Parse("#1A2232"), Stroke = SKColor.Parse("#263148"),
        Text = SKColor.Parse("#F3F6FB"), TextDim = SKColor.Parse("#98A4BA"), TextFaint = SKColor.Parse("#5F6B82"),
        Accent = SKColor.Parse("#4CC9F0"), AccentDeep = SKColor.Parse("#3B82F6"), Ok = SKColor.Parse("#3DDC97"),
        Warn = SKColor.Parse("#FFB547"), Danger = SKColor.Parse("#FF5470"), Demo = SKColor.Parse("#FFD166")
    };

    public static ClusterTheme Daylight { get; } = new()
    {
        IsDark = false,
        Bg0 = SKColor.Parse("#EEF1F6"), Bg1 = SKColor.Parse("#FFFFFF"), Bg2 = SKColor.Parse("#E4E9F1"), Stroke = SKColor.Parse("#C5CEDD"),
        Text = SKColor.Parse("#0B1220"), TextDim = SKColor.Parse("#44516A"), TextFaint = SKColor.Parse("#7C879C"),
        Accent = SKColor.Parse("#07709F"), AccentDeep = SKColor.Parse("#1D4ED8"), Ok = SKColor.Parse("#0B7A50"),
        Warn = SKColor.Parse("#B45F00"), Danger = SKColor.Parse("#C4122F"), Demo = SKColor.Parse("#8A5A00")
    };

    public SKColor For(WMT.Core.Ui.Severity s) => s switch
    {
        WMT.Core.Ui.Severity.Danger => Danger,
        WMT.Core.Ui.Severity.Warn => Warn,
        _ => Accent
    };
}
