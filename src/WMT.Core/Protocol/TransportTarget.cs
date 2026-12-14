using System.Net;

namespace WMT.Core.Protocol;

public enum TransportKind { Ble, Tcp, ClassicSpp, Serial, Demo }

/// <summary>What the user typed in the connection box. "192.168.4.1[:port]" or "tcp:host[:port]" = Wi-Fi bridge, "com:COM3[@baud]" = desktop serial port, "spp:Name" = Android classic Bluetooth, anything else = BLE device name.</summary>
public sealed record TransportTarget(TransportKind Kind, string Name, int Port = 0)
{
    public static TransportTarget Parse(string? text, int defaultTcpPort = 23)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) throw new ArgumentException("Enter the adapter's Bluetooth name (or an IP address).");
        if (t.Equals("demo", StringComparison.OrdinalIgnoreCase) || t.StartsWith("demo:", StringComparison.OrdinalIgnoreCase))
            return new(TransportKind.Demo, "demo");   // simulated ECU, no hardware
        if (t.StartsWith("com:", StringComparison.OrdinalIgnoreCase) || t.StartsWith("serial:", StringComparison.OrdinalIgnoreCase))
        {   // desktop: "com:COM3", "serial:/dev/tty.usbserial-1410@57600"  (baud after '@', default 115200)
            var rest = t[(t.IndexOf(':') + 1)..].Trim(); int baud = 115200; int at = rest.LastIndexOf('@');
            if (at > 0) { if (!int.TryParse(rest[(at + 1)..], out baud) || baud < 1200) throw new ArgumentException($"Bad baud rate in '{t}'."); rest = rest[..at]; }
            return new(TransportKind.Serial, rest, baud);
        }
        if (t.StartsWith("spp:", StringComparison.OrdinalIgnoreCase)) return new(TransportKind.ClassicSpp, t[4..].Trim());
        if (t.StartsWith("ble:", StringComparison.OrdinalIgnoreCase)) return new(TransportKind.Ble, t[4..].Trim());
        if (t.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) return Tcp(t[4..], defaultTcpPort);
        // bare "a.b.c.d" or "a.b.c.d:port"
        int colon = t.LastIndexOf(':');
        var hostPart = colon > 0 && t.Count(c => c == ':') == 1 ? t[..colon] : t;
        if (IPAddress.TryParse(hostPart, out _) || IPAddress.TryParse(t, out _)) return Tcp(t, defaultTcpPort);
        return new(TransportKind.Ble, t);
    }

    static TransportTarget Tcp(string s, int defPort)
    {
        s = s.Trim(); int c = s.LastIndexOf(':');
        if (c > 0 && s.Count(x => x == ':') == 1)
        {
            if (!int.TryParse(s[(c + 1)..], out var p) || p is < 1 or > 65535) throw new ArgumentException($"Bad port in '{s}'.");
            return new(TransportKind.Tcp, s[..c], p);
        }
        return new(TransportKind.Tcp, s, defPort);
    }
}

public interface ITransportFactory
{
    IEcuTransport Create(TransportTarget target);
}
