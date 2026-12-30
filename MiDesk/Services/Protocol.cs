// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace MiDesk.Services;

public sealed class Envelope
{
    public string Type { get; set; } = "";
    public JsonElement? Payload { get; set; }

    [JsonIgnore]
    public byte[]? Binary { get; set; }
}

/// <summary>Tramas: 4 bytes longitud JSON + 4 bytes longitud binaria + JSON + binario.</summary>
public static class Protocol
{
    private static readonly JsonSerializerOptions Opts = new(JsonSerializerDefaults.Web);

    public static async Task SendAsync(Stream s, string type, object? payload = null,
        byte[]? binary = null, CancellationToken ct = default)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new { type, payload }, Opts);
        var header = new byte[8];
        BitConverter.TryWriteBytes(header.AsSpan(0, 4), json.Length);
        BitConverter.TryWriteBytes(header.AsSpan(4, 4), binary?.Length ?? 0);
        await s.WriteAsync(header, ct).ConfigureAwait(false);
        await s.WriteAsync(json, ct).ConfigureAwait(false);
        if (binary is { Length: > 0 })
            await s.WriteAsync(binary, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    public const int DefaultMaxJson = 4_000_000;
    public const int DefaultMaxBinary = 64_000_000;
    /// <summary>Tope de texto de chat o portapapeles: por encima, la trama JSON superaría DefaultMaxJson y cerraría la sesión.</summary>
    public const int MaxTextChars = 256 * 1024;

    public static async Task<Envelope> ReceiveAsync(Stream s, int maxJson = DefaultMaxJson,
        int maxBinary = DefaultMaxBinary, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxJson);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBinary);
        var header = new byte[8];
        await s.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        var hl = BitConverter.ToInt32(header, 0);
        var bl = BitConverter.ToInt32(header, 4);
        if (hl < 0 || hl > maxJson || bl < 0 || bl > maxBinary)
            throw new InvalidDataException("trama inválida");
        var json = new byte[hl];
        await s.ReadExactlyAsync(json, ct).ConfigureAwait(false);
        byte[]? bin = null;
        if (bl > 0)
        {
            bin = new byte[bl];
            await s.ReadExactlyAsync(bin, ct).ConfigureAwait(false);
        }
        var env = JsonSerializer.Deserialize<Envelope>(json, Opts)
                  ?? throw new InvalidDataException("trama vacía");
        env.Binary = bin;
        return env;
    }

    public static T? Get<T>(this Envelope e) =>
        e.Payload is null ? default : e.Payload.Value.Deserialize<T>(Opts);
}

/// <summary>Utilidades de red compartidas por host, invitado y relay.</summary>
public static class NetUtil
{
    /// <summary>
    /// Activa el keepalive TCP (30 s, 3 reintentos) si el flujo es una conexión TCP.
    /// Así el sistema detecta un equipo caído o suspendido y cierra la conexión en
    /// lugar de dejar la sesión colgada para siempre.
    /// </summary>
    public static void EnableKeepAlive(Stream stream)
    {
        if (stream is not System.Net.Sockets.NetworkStream ns) return;
        try
        {
            var socket = ns.Socket;
            socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Socket,
                System.Net.Sockets.SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Tcp,
                System.Net.Sockets.SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Tcp,
                System.Net.Sockets.SocketOptionName.TcpKeepAliveInterval, 10);
            socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Tcp,
                System.Net.Sockets.SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch { }
    }

    public static string LocalIPv4()
    {
        try
        {
            using var s = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
            s.Connect("8.8.8.8", 65530);
            return ((System.Net.IPEndPoint)s.LocalEndPoint!).Address.ToString();
        }
        catch { return "127.0.0.1"; }
    }

    public static async Task WriteLineAsync(Stream s, string line, CancellationToken ct = default)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(line + "\n");
        await s.WriteAsync(bytes, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    public const int DefaultMaxLineLength = 4096;

    /// <summary>
    /// Lee una línea terminada en LF sin consumir bytes posteriores (importante cuando
    /// después hay datos binarios/TLS en el mismo flujo). El límite es configurable.
    /// </summary>
    public static async Task<string> ReadLineAsync(Stream s, int maxLength = DefaultMaxLineLength,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
        var sb = new System.Text.StringBuilder();
        var one = new byte[1];
        while (true)
        {
            var n = await s.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException();
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') sb.Append((char)one[0]);
            if (sb.Length > maxLength) throw new InvalidDataException("línea demasiado larga");
        }
        return sb.ToString();
    }
}
