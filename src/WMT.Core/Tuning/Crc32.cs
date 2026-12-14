namespace WMT.Core.Tuning;

/// <summary>Standard CRC-32 (IEEE 802.3, as java.util.zip / zlib), for comparing a page read with the ECU's own checksum.</summary>
public static class Crc32
{
    static readonly uint[] T = Build();
    static uint[] Build() { var t = new uint[256]; for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; } return t; }
    public static uint Of(ReadOnlySpan<byte> data) { uint c = 0xFFFFFFFF; foreach (var b in data) c = T[(c ^ b) & 0xFF] ^ (c >> 8); return ~c; }
}
