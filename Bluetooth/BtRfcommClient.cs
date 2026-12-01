using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using OneMinusBuds.Protocol;

namespace OneMinusBuds.Bluetooth;

internal sealed class BtUuidEndPoint : EndPoint
{
    private readonly ulong _addr;
    private readonly Guid _serviceUuid;

    public BtUuidEndPoint(ulong addr, Guid serviceUuid)
    {
        _addr = addr;
        _serviceUuid = serviceUuid;
    }

    public override AddressFamily AddressFamily => (AddressFamily)32; // AF_BTH

    public override SocketAddress Serialize()
    {
        var sa = new SocketAddress((AddressFamily)32, 30); // SOCKADDR_BTH
        for (int i = 0; i < 8; i++) sa[2 + i] = (byte)((_addr >> (8 * i)) & 0xFF);
        byte[] g = _serviceUuid.ToByteArray();
        for (int i = 0; i < 16; i++) sa[10 + i] = g[i];
        return sa;
    }

    public override EndPoint Create(SocketAddress socketAddress) => this;
}

/// <summary>
/// Manages a persistent Winsock AF_BTH RFCOMM stream connection to an earbud device.
/// </summary>
public sealed class BtRfcommClient : IDisposable
{
    private const AddressFamily AfBth = (AddressFamily)32;
    private const ProtocolType BthProtoRfcomm = (ProtocolType)3;

    private Socket? _socket;
    private readonly object _sendLock = new();
    private CancellationTokenSource? _readerCts;
    private Task? _readerTask;

    public event Action<OpoMessage, byte[]>? MessageReceived;
    public event Action<string>? Disconnected;

    public bool IsConnected => _socket is { Connected: true };
    public Guid? ConnectedServiceUuid { get; private set; }

    public void Connect(ulong btAddress)
    {
        Close();

        Guid[] candidates =
        {
            OpoCodec.SppUuidFallback,
            OpoCodec.SppUuidPrimary,
            OpoCodec.SppUuidPlain
        };

        Exception? lastError = null;
        foreach (var uuid in candidates)
        {
            Socket? sock = null;
            try
            {
                sock = new Socket(AfBth, SocketType.Stream, BthProtoRfcomm)
                {
                    SendTimeout = 2500,
                    ReceiveTimeout = 0
                };
                sock.Connect(new BtUuidEndPoint(btAddress, uuid));
                _socket = sock;
                ConnectedServiceUuid = uuid;
                StartReader();
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                try { sock?.Dispose(); } catch { }
            }
        }

        throw new InvalidOperationException($"Unable to open RFCOMM socket to {BtDeviceDiscovery.FormatMac(btAddress)}: {lastError?.Message}", lastError);
    }

    public void SendRaw(byte[] data)
    {
        lock (_sendLock)
        {
            if (_socket == null || !_socket.Connected)
                throw new InvalidOperationException("Bluetooth RFCOMM socket is not connected.");
            int offset = 0;
            while (offset < data.Length)
            {
                int sent = _socket.Send(data, offset, data.Length - offset, SocketFlags.None);
                if (sent <= 0) throw new IOException("RFCOMM send returned 0 bytes.");
                offset += sent;
            }
        }
    }

    private void StartReader()
    {
        _readerCts = new CancellationTokenSource();
        var token = _readerCts.Token;
        _readerTask = Task.Run(() => ReaderLoop(token), token);
    }

    private void ReaderLoop(CancellationToken ct)
    {
        var framer = new OpoPacketFramer();
        var buf = new byte[4096];
        string reason = "Connection closed by earbuds";

        try
        {
            while (!ct.IsCancellationRequested && _socket is { Connected: true } sock)
            {
                int n = sock.Receive(buf);
                if (n <= 0) break;

                var decoded = framer.Push(buf.AsSpan(0, n));
                foreach (var frame in decoded)
                {
                    MessageReceived?.Invoke(frame.Message, frame.RawFrame);
                }
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                reason = ex.Message;
        }

        if (!ct.IsCancellationRequested)
            Disconnected?.Invoke(reason);
    }

    public void Close()
    {
        var cts = Interlocked.Exchange(ref _readerCts, null);
        try { cts?.Cancel(); } catch { }
        var sock = Interlocked.Exchange(ref _socket, null);
        try { sock?.Close(); } catch { }
        try { sock?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
        ConnectedServiceUuid = null;
    }

    public void Dispose() => Close();
}
