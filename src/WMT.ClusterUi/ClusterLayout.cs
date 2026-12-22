namespace WMT.ClusterUi;

public enum ClusterMode { Drive, Pit }

public readonly record struct Box(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public float Cx => X + W / 2;
    public float Cy => Y + H / 2;
}

/// <summary>Geometry for 7" (1024×600 / 800×480) and 10" (1280×800 / 1280×720) landscape cluster screens.</summary>
public sealed record ClusterLayoutPlan(
    Box Bounds, Box ShiftBar, Box Alerts, Box Rpm, Box Afr, IReadOnlyList<Box> Slots, Box Trace, Box? Table, bool Compact)
{
    public static ClusterLayoutPlan Compute(float w, float h, ClusterMode mode)
    {
        bool compact = w <= 900 || h <= 520;
        float m = compact ? 8 : 12, g = compact ? 6 : 10;
        float nav = mode == ClusterMode.Drive ? 0 : 0;
        float top = m + nav;
        var shift = new Box(m, top, w - 2 * m, compact ? 28 : 36);
        var alerts = new Box(m, shift.Bottom + 4, w - 2 * m, compact ? 26 : 32);
        float bodyTop = alerts.Bottom + g;
        float bodyH = h - bodyTop - m;

        if (mode == ClusterMode.Pit)
        {
            float leftW = Math.Min(w * 0.46f, compact ? 420 : 560);
            var rpm = new Box(m, bodyTop, leftW, bodyH * 0.42f);
            var afr = new Box(m, rpm.Bottom + g, leftW, bodyH * 0.22f);
            float slotH = (bodyH - rpm.H - afr.H - 3 * g) ;
            float sw = (leftW - g) / 2;
            var slots = new List<Box>();
            float sy = afr.Bottom + g;
            for (int i = 0; i < 4; i++)
                slots.Add(new Box(m + (i % 2) * (sw + g), sy + (i / 2) * (slotH / 2 + g / 2), sw, Math.Max(48, slotH / 2 - g / 2)));
            var table = new Box(m + leftW + g, bodyTop, w - leftW - 2 * m - g, bodyH * 0.62f);
            var trace = new Box(table.X, table.Bottom + g, table.W, bodyTop + bodyH - table.Bottom - g);
            return new(new Box(0, 0, w, h), shift, alerts, rpm, afr, slots, trace, table, compact);
        }

        float rpmW = w * (compact ? 0.40f : 0.38f);
        float traceH = Math.Max(compact ? 70 : 96, bodyH * 0.20f);
        var rpmD = new Box(m, bodyTop, rpmW, bodyH - traceH - g);
        var afrD = new Box(rpmD.Right + g, bodyTop, w - rpmD.Right - g - m, compact ? 88 : 118);
        float gridTop = afrD.Bottom + g;
        float gridH = bodyH - afrD.H - traceH - 2 * g;
        int cols = 3, rows = 2;
        float tw = (afrD.W - (cols - 1) * g) / cols, th = (gridH - (rows - 1) * g) / rows;
        var slotsD = new List<Box>();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                slotsD.Add(new Box(afrD.X + c * (tw + g), gridTop + r * (th + g), tw, th));
        var traceD = new Box(m, bodyTop + bodyH - traceH, w - 2 * m, traceH);
        return new(new Box(0, 0, w, h), shift, alerts, rpmD, afrD, slotsD, traceD, null, compact);
    }

    public IEnumerable<Box> Cards => new[] { Rpm, Afr, Trace }.Concat(Slots).Concat(Table is { } t ? [t] : Array.Empty<Box>());
}
