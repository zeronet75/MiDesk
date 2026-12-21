// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>
/// Stream fiable y ordenado sobre UDP para P2P (hole punching). Cada datagrama lleva
/// cabecera de 18 bytes (magia, versión, flags, conexión, secuencia y ACK acumulativo),
/// se fragmenta en bloques de 1200 bytes y se reenvía con ventana + retransmisión.
/// Se envuelve con TLS en <see cref="SecureTransport"/> como cualquier otro Stream.
/// </summary>
public sealed class ReliableUdpStream : Stream
{
    private const int HeaderSize = 18;
    private const int MaxPayload = 1200;
    private const int WindowPackets = 512;
    private const int MaxSendBurst = 128;
    private const int MaxOutOfOrder = 2048;
    // Tope de memoria de los paquetes fuera de orden: sin él, 2048 fragmentos
    // grandes por sesión y por conexión podrían agotar la memoria antes de TLS.
    private const int MaxOutOfOrderBytes = 2 * 1024 * 1024;
    private const int WriteHighWater = 2 * 1024 * 1024;
    private const int RetransmitMs = 150;
    private const int CloseTimeoutMs = 1500;
    private const int SocketBufferBytes = 4 * 1024 * 1024;
    private static readonly byte[] Magic = { (byte)'M', (byte)'D', (byte)'U', (byte)'D' };

    public const byte FlagSyn = 0x01;
    public const byte FlagAck = 0x02;
    public const byte FlagFin = 0x04;
    public const byte FlagRst = 0x08;

    private sealed class Unacked
    {
        public byte[] Payload = Array.Empty<byte>();
        public long LastSent;
    }

    private readonly object _gate = new();
    private readonly uint _connId;
    private readonly bool _isServer;
    private readonly Action<byte[], IPEndPoint> _send;
    private readonly List<IPEndPoint>? _candidates;
    private readonly Action<ReliableUdpStream>? _onDispose;
    private Socket? _socket;
    private IPEndPoint? _remote;
    private bool _connected;
    private bool _remoteFin;
    private bool _closing;
    private bool _disposed;
    private uint? _pendingFinSeq;
    private long _pendingFinAt;
    // Hueco pendiente de un FIN: si no llega nada en este plazo, se da por cerrado el flujo.
    private const int FinWaitMs = 10_000;
    private TaskCompletionSource<bool>? _connectedTcs;
    private TaskCompletionSource<bool>? _readTcs;
    private TaskCompletionSource<bool>? _writeTcs;
    private uint _nextSendSeq = 1;
    private uint _nextRecvSeq = 1;
    private readonly Queue<byte[]> _unsent = new();
    private readonly Dictionary<uint, Unacked> _unacked = new();
    private readonly Dictionary<uint, byte[]> _outOfOrder = new();
    private long _outOfOrderBytes;
    private byte[] _inBuf = new byte[65536];
    private int _inPos;
    private int _inLen;
    private int _queuedBytes;
    private CancellationTokenSource? _pumpCts;
    private readonly SemaphoreSlim _pumpSignal = new(0, 1);
    private readonly CancellationTokenSource _lifeCts = new();

    public IPEndPoint? RemoteEndPoint
    {
        get { lock (_gate) return _remote; }
    }

    private ReliableUdpStream(uint connId, bool isServer, Action<byte[], IPEndPoint> send,
        List<IPEndPoint>? candidates, Action<ReliableUdpStream>? onDispose)
    {
        _connId = connId;
        _isServer = isServer;
        _send = send;
        _candidates = candidates;
        _onDispose = onDispose;
    }

    public static async Task<ReliableUdpStream> ConnectAsync(IReadOnlyList<IPEndPoint> endpoints,
        CancellationToken ct)
    {
        var candidates = endpoints.Where(e => e.AddressFamily == AddressFamily.InterNetwork)
            .Distinct().ToList();
        if (candidates.Count == 0)
            throw new InvalidOperationException("No hay endpoints UDP a los que conectar.");

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Evita desbordar el buffer UDP por defecto (64 KB) al enviar la ventana.
            socket.ReceiveBufferSize = SocketBufferBytes;
            socket.SendBufferSize = SocketBufferBytes;
        }
        catch
        {
            // algunos sistemas limitan el tamaño; se sigue con el valor por defecto
        }
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        var connId = (uint)Random.Shared.Next(1, int.MaxValue);
        var stream = new ReliableUdpStream(connId, isServer: false,
            (data, ep) => SendSocket(socket, data, ep), candidates, null)
        {
            _socket = socket
        };
        _ = Task.Run(() => stream.ReceiveLoopAsync(socket, stream._lifeCts.Token),
            CancellationToken.None);
        try
        {
            await stream.HandshakeAsync(ct).ConfigureAwait(false);
            stream.StartPump();
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal static ReliableUdpStream CreateServer(uint connId, IPEndPoint remote,
        Action<byte[], IPEndPoint> send, Action<ReliableUdpStream>? onDispose)
    {
        var stream = new ReliableUdpStream(connId, isServer: true, send, null, onDispose)
        {
            _remote = remote,
            _connected = true
        };
        stream.ResendSynAck();
        stream.StartPump();
        return stream;
    }

    internal static bool TryParseHeader(byte[] data, out uint connId, out byte flags)
    {
        connId = 0;
        flags = 0;
        if (data.Length < HeaderSize || data[4] != 1) return false;
        if (data[0] != Magic[0] || data[1] != Magic[1] || data[2] != Magic[2] || data[3] != Magic[3])
            return false;
        flags = data[5];
        connId = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(6, 4));
        return connId != 0;
    }

    private async Task HandshakeAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _connectedTcs = tcs;

        var syn = BuildPacket(FlagSyn, 0, 0, null);
        var first = true;
        while (!ct.IsCancellationRequested && !tcs.Task.IsCompleted)
        {
            List<IPEndPoint> targets;
            lock (_gate) targets = _candidates!.ToList();
            if (first && targets.Count > 1)
            {
                // Prioriza el primer candidato (LAN) antes de probar también el público.
                first = false;
                SendSafe(syn, targets[0]);
                try
                {
                    await Task.WhenAny(tcs.Task, Task.Delay(80, ct)).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                continue;
            }
            first = false;
            foreach (var ep in targets) SendSafe(syn, ep);
            try
            {
                await Task.WhenAny(tcs.Task, Task.Delay(150, ct)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(Socket socket, CancellationToken ct)
    {
        var buffer = new byte[65536];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                SocketReceiveFromResult result;
                try
                {
                    result = await socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, any, ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException)
                {
                    if (ct.IsCancellationRequested) break;
                    continue;
                }

                if (result.ReceivedBytes <= 0) continue;
                var data = new byte[result.ReceivedBytes];
                Buffer.BlockCopy(buffer, 0, data, 0, result.ReceivedBytes);
                var from = result.RemoteEndPoint as IPEndPoint;
                if (from is not null) OnDatagram(data, from);
            }
        }
        catch
        {
            // el socket se cerró
        }
        finally
        {
            lock (_gate)
            {
                _remoteFin = true;
                _readTcs?.TrySetResult(true);
                _readTcs = null;
                Monitor.PulseAll(_gate);
            }
        }
    }

    internal void OnDatagram(byte[] data, IPEndPoint from)
    {
        if (!TryParseHeader(data, out var connId, out var flags) || connId != _connId) return;
        var seq = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(10, 4));
        var ack = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(14, 4));
        byte[]? payload = data.Length > HeaderSize ? data[HeaderSize..] : null;
        // Un peer legítimo fragmenta a MaxPayload: un fragmento mayor es un abuso y se descarta.
        if (payload is { Length: > MaxPayload }) return;

        IPEndPoint? expectedRemote;
        lock (_gate) expectedRemote = _remote;
        if (expectedRemote is not null && !expectedRemote.Equals(from)) return;
        if (expectedRemote is null && (flags & FlagSyn) == 0) return;

        if ((flags & FlagRst) != 0)
        {
            lock (_gate)
            {
                _remoteFin = true;
                _pendingFinSeq = null;
                _readTcs?.TrySetResult(true);
                _readTcs = null;
                _writeTcs?.TrySetResult(true);
                _writeTcs = null;
                Monitor.PulseAll(_gate);
            }
            return;
        }

        if ((flags & FlagSyn) != 0)
        {
            if (_isServer)
            {
                ResendSynAck();
                return;
            }
            if ((flags & FlagAck) != 0)
            {
                TaskCompletionSource<bool>? tcs;
                var connectedNow = false;
                lock (_gate)
                {
                    if (_remote is not null && !_remote.Equals(from)) return;
                    if (!_connected)
                    {
                        _remote = from;
                        _connected = true;
                        connectedNow = true;
                    }
                    tcs = _connectedTcs;
                    _connectedTcs = null;
                }
                if (connectedNow && !_isServer) Log.Write($"P2P UDP conectado con {from}.");
                tcs?.TrySetResult(true);
            }
            return;
        }

        TaskCompletionSource<bool>? readTcs = null;
        TaskCompletionSource<bool>? writeTcs = null;
        var needAck = false;
        uint ackToSend = 0;
        IPEndPoint? replyTo = null;

        lock (_gate)
        {
            if (_disposed || !_connected) return;
            if (_remote is null || !_remote.Equals(from)) return;

            if (ack > 0)
            {
                var removed = false;
                foreach (var key in _unacked.Keys.Where(k => k < ack).ToList())
                {
                    if (_unacked.Remove(key)) removed = true;
                }
                if (removed) Monitor.PulseAll(_gate);
                if (_queuedBytes < WriteHighWater && _writeTcs is not null)
                {
                    writeTcs = _writeTcs;
                    _writeTcs = null;
                }
            }

            if (payload is { Length: > 0 })
            {
                if (seq == _nextRecvSeq)
                {
                    // Se avanza solo si cabe: si no, no se ACKea y el emisor espera.
                    if (AppendLocked(payload))
                    {
                        _nextRecvSeq++;
                        while (_outOfOrder.Remove(_nextRecvSeq, out var next))
                        {
                            _outOfOrderBytes -= next.Length;
                            // Si no cabe se devuelve a la cola: nada se pierde.
                            if (!AppendLocked(next)) { _outOfOrder[_nextRecvSeq] = next; _outOfOrderBytes += next.Length; break; }
                            _nextRecvSeq++;
                        }
                        // Contrapresión: con el consumidor retrasado no se confirma.
                        needAck = _inLen - _inPos < AckHighWater;
                        if (readTcs is null) readTcs = _readTcs;
                        _readTcs = null;
                        Monitor.PulseAll(_gate);
                    }
                }
                else if (seq > _nextRecvSeq && seq - _nextRecvSeq < MaxOutOfOrder)
                {
                    // Con el tope de memoria superado no se acepta más: sin ACK, el emisor reintenta.
                    if (!_outOfOrder.ContainsKey(seq) && _outOfOrderBytes + payload.Length <= MaxOutOfOrderBytes)
                    {
                        _outOfOrder[seq] = payload;
                        _outOfOrderBytes += payload.Length;
                        needAck = true;
                    }
                }
                else if (seq < _nextRecvSeq)
                {
                    needAck = true; // duplicado: reenviar ACK
                }
            }
            else if ((flags & FlagAck) != 0)
            {
                needAck = false;
            }

            if ((flags & FlagFin) != 0)
            {
                needAck = true;
                if (!_remoteFin)
                {
                    if (seq == _nextRecvSeq && _outOfOrder.Count == 0)
                    {
                        _remoteFin = true;
                        _pendingFinSeq = null;
                        if (readTcs is null) readTcs = _readTcs;
                        _readTcs = null;
                        Monitor.PulseAll(_gate);
                    }
                    else if (seq > _nextRecvSeq && seq - _nextRecvSeq < MaxOutOfOrder)
                    {
                        _pendingFinSeq = seq;
                        _pendingFinAt = Environment.TickCount64;
                    }
                }
            }

            if (_pendingFinSeq is { } pendingFin && _nextRecvSeq == pendingFin &&
                _outOfOrder.Count == 0 && !_remoteFin)
            {
                _remoteFin = true;
                _pendingFinSeq = null;
                if (readTcs is null) readTcs = _readTcs;
                _readTcs = null;
                Monitor.PulseAll(_gate);
            }

            if (needAck && _remote is not null)
            {
                ackToSend = _nextRecvSeq;
                replyTo = _remote;
            }
        }

        if (needAck && replyTo is not null)
            SendSafe(BuildPacket(FlagAck, 0, ackToSend, null), replyTo);
        readTcs?.TrySetResult(true);
        writeTcs?.TrySetResult(true);
        SignalPump();
    }

    // Límite del búfer de recepción: sin tope, un peer podía agotar la memoria del host
    // antes de TLS. Al llenarse no se ACKea (contrapresión) y el dato se descarta.
    private const int MaxReceiveBuffer = 8 * 1024 * 1024;
    private const int AckHighWater = 1024 * 1024;

    /// <summary>Añade al búfer de entrada; false si no cabe (se descarta sin ACK).</summary>
    private bool AppendLocked(byte[] data)
    {
        if (_inPos == _inLen)
        {
            _inPos = 0;
            _inLen = 0;
        }
        if (_inLen - _inPos + data.Length > MaxReceiveBuffer) return false;
        if (_inBuf.Length - _inLen < data.Length)
        {
            var unread = _inLen - _inPos;
            var size = Math.Max(_inBuf.Length * 2, unread + data.Length + 4096);
            var next = new byte[size];
            Buffer.BlockCopy(_inBuf, _inPos, next, 0, unread);
            _inBuf = next;
            _inLen = unread;
            _inPos = 0;
        }
        Buffer.BlockCopy(data, 0, _inBuf, _inLen, data.Length);
        _inLen += data.Length;
        return true;
    }

    internal void ResendSynAck()
    {
        IPEndPoint? remote;
        lock (_gate) remote = _remote;
        if (remote is not null)
            SendSafe(BuildPacket(FlagSyn | FlagAck, 0, 1, null), remote);
    }

    private void StartPump()
    {
        _pumpCts = new CancellationTokenSource();
        _ = Task.Run(() => PumpLoopAsync(_pumpCts.Token));
        SignalPump();
    }

    private void SignalPump()
    {
        try
        {
            if (_pumpSignal.CurrentCount == 0) _pumpSignal.Release();
        }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task PumpLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sends = new List<(byte[] Packet, IPEndPoint Endpoint)>();
            TaskCompletionSource<bool>? writeTcs = null;
            var hasMore = false;
            var waitMs = Timeout.Infinite;

            lock (_gate)
            {
                if (_disposed) break;
                var remote = _remote;
                if (remote is null || !_connected) continue;
                var now = Environment.TickCount64;
                var window = WindowPackets - _unacked.Count;
                var burst = Math.Min(window, MaxSendBurst);
                while (burst > 0 && _unsent.Count > 0)
                {
                    var chunk = _unsent.Dequeue();
                    _queuedBytes -= chunk.Length;
                    var seq = _nextSendSeq++;
                    _unacked[seq] = new Unacked { Payload = chunk, LastSent = now };
                    sends.Add((BuildPacket(0, seq, _nextRecvSeq, chunk), remote));
                    burst--;
                    window--;
                }

                foreach (var (seq, state) in _unacked)
                {
                    if (now - state.LastSent < RetransmitMs) continue;
                    state.LastSent = now;
                    sends.Add((BuildPacket(0, seq, _nextRecvSeq, state.Payload), remote));
                }

                if (_queuedBytes < WriteHighWater && _writeTcs is not null)
                {
                    writeTcs = _writeTcs;
                    _writeTcs = null;
                }

                hasMore = _unsent.Count > 0 && window > 0;
                if (_unacked.Count > 0)
                {
                    var nextDue = _unacked.Values.Min(s => s.LastSent + RetransmitMs);
                    waitMs = (int)Math.Clamp(nextDue - now, 1, RetransmitMs);
                }

                // FIN esperando un hueco que no llega (el emisor ya no retransmite al cerrar):
                // cumplido el plazo se cierra la lectura en vez de quedarse la sesión colgada.
                if (_pendingFinSeq is not null)
                {
                    if (now - _pendingFinAt >= FinWaitMs)
                    {
                        _remoteFin = true;
                        _pendingFinSeq = null;
                        _readTcs?.TrySetResult(true);
                        _readTcs = null;
                        Monitor.PulseAll(_gate);
                    }
                    else
                    {
                        var due = (int)Math.Clamp(_pendingFinAt + FinWaitMs - now, 1, 1000);
                        waitMs = waitMs == Timeout.Infinite ? due : Math.Min(waitMs, due);
                    }
                }
            }

            foreach (var (packet, endpoint) in sends) SendSafe(packet, endpoint);
            writeTcs?.TrySetResult(true);
            if (hasMore) continue;

            try
            {
                if (waitMs == Timeout.Infinite)
                    await _pumpSignal.WaitAsync(ct).ConfigureAwait(false);
                else
                    await _pumpSignal.WaitAsync(waitMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
    }

    private byte[] BuildPacket(byte flags, uint seq, uint ack, byte[]? payload)
    {
        var packet = new byte[HeaderSize + (payload?.Length ?? 0)];
        Magic.CopyTo(packet, 0);
        packet[4] = 1;
        packet[5] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(6, 4), _connId);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(10, 4), seq);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(14, 4), ack);
        if (payload is { Length: > 0 }) payload.CopyTo(packet, HeaderSize);
        return packet;
    }

    private void SendSafe(byte[] packet, IPEndPoint endpoint)
    {
        try { _send(packet, endpoint); } catch { }
    }

    private static void SendSocket(Socket socket, byte[] packet, IPEndPoint endpoint)
    {
        try { socket.SendTo(packet, endpoint); } catch { }
    }

    private void EnqueueLocked(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var take = Math.Min(MaxPayload, data.Length - offset);
            var chunk = data.Slice(offset, take).ToArray();
            _unsent.Enqueue(chunk);
            _queuedBytes += take;
            offset += take;
        }
    }

    public override bool CanRead => !_disposed;
    public override bool CanWrite => !_disposed && !_closing;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0) return 0;
        while (true)
        {
            Task<bool>? wait = null;
            lock (_gate)
            {
                if (_inPos < _inLen)
                {
                    var n = Math.Min(buffer.Length, _inLen - _inPos);
                    _inBuf.AsSpan(_inPos, n).CopyTo(buffer.Span);
                    _inPos += n;
                    if (_inPos == _inLen) { _inPos = 0; _inLen = 0; }
                    return n;
                }
                if (_remoteFin || _disposed) return 0;
                _readTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = _readTcs.Task;
            }
            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count == 0) return 0;
        lock (_gate)
        {
            while (true)
            {
                if (_inPos < _inLen)
                {
                    var n = Math.Min(count, _inLen - _inPos);
                    Buffer.BlockCopy(_inBuf, _inPos, buffer, offset, n);
                    _inPos += n;
                    if (_inPos == _inLen) { _inPos = 0; _inLen = 0; }
                    return n;
                }
                if (_remoteFin || _disposed) return 0;
                Monitor.Wait(_gate, 100);
            }
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            Task<bool>? wait = null;
            var added = false;
            lock (_gate)
            {
                if (_disposed || _closing) throw new IOException("Stream UDP cerrado.");
                if (_queuedBytes < WriteHighWater)
                {
                    var take = Math.Min(MaxPayload, buffer.Length - offset);
                    var chunk = buffer.Slice(offset, take).ToArray();
                    _unsent.Enqueue(chunk);
                    _queuedBytes += take;
                    offset += take;
                    added = true;
                }
                else
                {
                    _writeTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    wait = _writeTcs.Task;
                }
            }
            if (added)
            {
                SignalPump();
                continue;
            }
            await wait!.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            if (_disposed || _closing) throw new IOException("Stream UDP cerrado.");
            EnqueueLocked(buffer.AsSpan(offset, count));
        }
        SignalPump();
    }

    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        Action<ReliableUdpStream>? onDispose = null;
        var notify = false;
        var waitDrain = false;
        lock (_gate)
        {
            if (_disposed) return;
            waitDrain = disposing && _connected;
            if (!_closing)
            {
                _closing = true;
                _writeTcs?.TrySetResult(true);
                _writeTcs = null;
                Monitor.PulseAll(_gate);
            }
        }
        if (!disposing) waitDrain = false;
        if (waitDrain)
        {
            SignalPump();
            var deadline = Environment.TickCount64 + CloseTimeoutMs;
            lock (_gate)
            {
                while (!_disposed && !_remoteFin && (_unsent.Count > 0 || _unacked.Count > 0))
                {
                    var remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0) break;
                    Monitor.Wait(_gate, (int)Math.Min(remaining, 100));
                }
            }
        }

        lock (_gate)
        {
            if (_disposed) return;
            notify = _connected;
            if (notify && _remote is not null)
                SendSafe(BuildPacket(FlagFin | FlagAck, _nextSendSeq, _nextRecvSeq, null), _remote);
            _disposed = true;
            _pumpCts?.Cancel();
            _lifeCts.Cancel();
            try { _pumpSignal.Release(); } catch { }
            _readTcs?.TrySetResult(true);
            _readTcs = null;
            _writeTcs?.TrySetResult(true);
            _writeTcs = null;
            Monitor.PulseAll(_gate);
            onDispose = _onDispose;
        }
        if (disposing)
        {
            try { _socket?.Dispose(); } catch { }
            _pumpCts?.Dispose();
            _pumpSignal.Dispose();
            _lifeCts.Dispose();
        }
        onDispose?.Invoke(this);
        base.Dispose(disposing);
    }
}
