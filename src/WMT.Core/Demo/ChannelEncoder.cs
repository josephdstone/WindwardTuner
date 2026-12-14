using WMT.Core.Ini;

namespace WMT.Core.Demo;

/// <summary>Inverse of the decoder: writes a user-unit value into a raw realtime block using the INI's offset/type/scale/translate.</summary>
public static class ChannelEncoder
{
    public static bool Set(EcuDefinition def, byte[] block, string channel, double value)
    {
        if (!def.Channels.TryGetValue(channel, out var ch) || ch.Kind != ChannelKind.Scalar || ch.ScaleExpr != null || ch.TranslateExpr != null) return false;
        if (ch.Offset + ch.Size > block.Length) return false;
        double raw = Math.Round(value / ch.Scale - ch.Translate);          // user = (raw + translate) * scale
        long r;
        switch (ch.Type)
        {
            case "U08": r = (long)Math.Clamp(raw, 0, 255); break;
            case "S08": r = (long)Math.Clamp(raw, -128, 127) & 0xFF; break;
            case "U16": r = (long)Math.Clamp(raw, 0, 65535); break;
            case "S16": r = (long)Math.Clamp(raw, -32768, 32767) & 0xFFFF; break;
            default: return false;
        }
        for (int i = 0; i < ch.Size; i++)
        {
            int shift = def.BigEndian ? 8 * (ch.Size - 1 - i) : 8 * i;
            block[ch.Offset + i] = (byte)(r >> shift);
        }
        return true;
    }
}
