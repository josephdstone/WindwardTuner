using WMT.Core.Protocol;
namespace WMT.App;

public sealed class PlatformTransportFactory : ITransportFactory
{
    public IEcuTransport Create(TransportTarget t) => t.Kind switch
    {
        TransportKind.Tcp => new TcpTransport(t.Name, t.Port),
        TransportKind.Ble => new BleUartTransport(new PluginBleGattDevice(), t.Name),
#if ANDROID
        TransportKind.ClassicSpp => new BluetoothSppTransport(t.Name),
#endif
#if WINDOWS || MACCATALYST
        TransportKind.Serial => new WMT.Transports.Serial.SerialPortTransport(t.Name, t.Port),
#endif
        _ => throw new FatalLinkException("That connection type is not available on this device. Use a BLE adapter (phones/tablets) or a serial port (Windows/macOS).")
    };
}
