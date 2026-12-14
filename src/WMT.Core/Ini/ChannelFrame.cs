using System.Buffers.Binary;

namespace WMT.Core.Ini;

/// <summary>
/// One raw realtime block decoded through the firmware's channel definitions.
/// Values come only from the bytes the ECU sent (plus tune constants for derived channels); nothing is simulated.
/// </summary>
public sealed class ChannelFrame
{
    readonly EcuDefinition _def;
    readonly IReadOnlyList<(int Offset, byte[] Data)> _segs;
    readonly IReadOnlyDictionary<string, double> _constants;
    readonly Dictionary<string, double?> _cache = new();
    HashSet<string>? _inProgress;
    readonly Dictionary<string, Expression> _parsed;

    public DateTime ReceivedUtc { get; } = DateTime.UtcNow;

    /// <summary>One contiguous block starting at <paramref name="baseOffset"/> of the realtime area.</summary>
    public ChannelFrame(EcuDefinition def, byte[] raw, int baseOffset = 0,
        IReadOnlyDictionary<string, double>? constants = null, Dictionary<string, Expression>? parsedCache = null)
        : this(def, [(baseOffset, raw)], constants, parsedCache) { }

    /// <summary>Several disjoint ranges of the realtime area (polling only the bytes that are needed).</summary>
    public ChannelFrame(EcuDefinition def, IReadOnlyList<(int Offset, byte[] Data)> segments,
        IReadOnlyDictionary<string, double>? constants = null, Dictionary<string, Expression>? parsedCache = null)
    {
        _def = def; _segs = segments;
        _constants = constants ?? new Dictionary<string, double>();
        _parsed = parsedCache ?? new();
    }

    /// <summary>Value of a channel, or null if the channel is unknown, outside the received bytes, or cannot be evaluated.</summary>
    public double? TryGet(string name)
    {
        if (_cache.TryGetValue(name, out var cached)) return cached;
        double? v = null;
        if (_def.Channels.TryGetValue(name, out var ch))
        {
            try { v = Compute(ch); } catch (Exception e) when (e is UnresolvedSymbolException or NotSupportedException or FormatException) { v = null; }
        }
        _cache[name] = v;
        return v;
    }

    public double Get(string name) => TryGet(name) ?? throw new KeyNotFoundException($"Channel '{name}' unavailable");

    double? Compute(OutputChannel ch)
    {
        switch (ch.Kind)
        {
            case ChannelKind.Scalar:
            {
                if (!TryRaw(ch, out var raw)) return null;
                double scale = ch.ScaleExpr == null ? ch.Scale : Eval(ch.Name + "#scale", ch.ScaleExpr);
                double trans = ch.TranslateExpr == null ? ch.Translate : Eval(ch.Name + "#translate", ch.TranslateExpr);
                return (raw + trans) * scale;   // TunerStudio: user = (raw + translate) * scale
            }
            case ChannelKind.Bits:
            {
                if (!TryRaw(ch, out var raw)) return null;
                long mask = (1L << (ch.BitHigh - ch.BitLow + 1)) - 1;
                return ((long)raw >> ch.BitLow) & mask;
            }
            default:
                if (!(_inProgress ??= new()).Add(ch.Name)) throw new UnresolvedSymbolException(ch.Name); // cycle guard
                try
                {
                    if (!_parsed.TryGetValue(ch.Name, out var ex)) _parsed[ch.Name] = ex = Expression.Parse(ch.Expr!);
                    return ex.Evaluate(Resolve);
                }
                finally { _inProgress!.Remove(ch.Name); }
        }
    }

    double Eval(string key, string text)
    {
        if (!_parsed.TryGetValue(key, out var ex)) _parsed[key] = ex = Expression.Parse(text);
        return ex.Evaluate(Resolve);
    }

    double Resolve(string name)
    {
        if (_def.Channels.ContainsKey(name)) return TryGet(name) ?? throw new UnresolvedSymbolException(name);
        if (_constants.TryGetValue(name, out var c)) return c;
        throw new UnresolvedSymbolException(name);
    }

    bool TryRaw(OutputChannel ch, out double raw)
    {
        raw = 0;
        byte[]? data = null; int o = 0;
        foreach (var (off, d) in _segs)
            if (ch.Offset >= off && ch.Offset + ch.Size <= off + d.Length) { data = d; o = ch.Offset - off; break; }
        if (data == null) return false;
        var s = new ReadOnlySpan<byte>(data, o, ch.Size);
        bool be = _def.BigEndian;
        raw = ch.Type switch
        {
            "U08" => s[0],
            "S08" => (sbyte)s[0],
            "U16" => be ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s),
            "S16" => be ? BinaryPrimitives.ReadInt16BigEndian(s) : BinaryPrimitives.ReadInt16LittleEndian(s),
            "U32" => be ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s),
            "S32" => be ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s),
            "F32" => be ? BinaryPrimitives.ReadSingleBigEndian(s) : BinaryPrimitives.ReadSingleLittleEndian(s),
            _ => throw new FormatException(ch.Type)
        };
        return true;
    }
}
