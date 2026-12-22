using System.IO.Ports;
using WMT.Core.Protocol;

namespace WMT.Transports.Serial;

/// <summary>Plain serial port (USB-serial cable, or a paired Bluetooth-SPP adapter exposed as a COM/tty port). Desktop only.</summary>
public sealed class SerialPortTransport(string portName, int baud = 115200) : IEcuTransport
{
    SerialPort? _port;

    public static string[] AvailablePorts() => SerialPort.GetPortNames();

    public Task OpenAsync(CancellationToken ct)
    {
        try
        {
            _port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One) { ReadTimeout = SerialPort.InfiniteTimeout, WriteTimeout = 1000 };
            _port.Open();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException or InvalidOperationException or IOException)
        {
            throw new FatalLinkException($"Cannot open {portName}: {e.Message} (is it in use by another program?)", e);
        }
        return Task.CompletedTask;
    }

    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var port = _port ?? throw new IOException($"{portName} is not open.");
        var a = data.ToArray(); port.Write(a, 0, a.Length); return Task.CompletedTask;
    }

    // SerialPort's stream ignores cancellation on some platforms, so wait on BytesToRead with a short sleep instead of blocking.
    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        var port = _port ?? throw new IOException($"{portName} is not open.");
        while (port.BytesToRead == 0) { ct.ThrowIfCancellationRequested(); await Task.Delay(2, ct); }
        var tmp = new byte[Math.Min(buffer.Length, port.BytesToRead)];
        int n = port.Read(tmp, 0, tmp.Length);
        tmp.AsSpan(0, n).CopyTo(buffer.Span);
        return n;
    }

    public async Task DiscardInputAsync(CancellationToken ct)
    {
        await Task.Delay(30, ct);
        try { _port?.DiscardInBuffer(); } catch (Exception e) when (e is InvalidOperationException or IOException) { }
    }

    public ValueTask DisposeAsync()
    {
        try { _port?.Dispose(); } catch (Exception) { /* closing a yanked USB adapter must not crash the UI */ }
        _port = null;
        return ValueTask.CompletedTask;
    }
}
