// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Conecta al relay/host directamente o mediante un proxy HTTP CONNECT.
/// Negocia Basic o NTLMv2 según el reto 407 del proxy.
/// </summary>
public static class ProxyService
{
    public static async Task<Stream> ConnectAsync(string host, int port, AppConfig config, CancellationToken ct)
    {
        var useProxy = config.ProxyMode is "auto" or "manual"
                       && !string.IsNullOrWhiteSpace(config.ProxyServer)
                       && config.ProxyPort is > 0 and < 65536;

        var tcp = new TcpClient();
        Stream? stream = null;
        try
        {
            if (!useProxy)
            {
                await tcp.ConnectAsync(host, port, ct);
                EnableKeepAlive(tcp);
                return tcp.GetStream();
            }

            await tcp.ConnectAsync(config.ProxyServer, config.ProxyPort, ct);
            EnableKeepAlive(tcp);
            stream = tcp.GetStream();

            var response = await SendConnectAsync(stream, host, port, null, ct);
            if (response.Status == 200) return stream;

            if (string.IsNullOrEmpty(config.ProxyUser))
                throw new InvalidOperationException("El proxy exige autenticación: " + response.StatusLine);

            var hasNtlm = response.HasScheme("NTLM");
            var hasBasic = response.HasScheme("Basic");

            if (hasNtlm)
            {
                var token = response.SchemeToken("NTLM");
                if (string.IsNullOrEmpty(token))
                {
                    var type1 = Convert.ToBase64String(NtlmClient.CreateType1());
                    response = await SendConnectAsync(stream, host, port, "NTLM " + type1, ct);
                    if (response.Status == 200) return stream;
                    token = response.SchemeToken("NTLM");
                }

                if (!string.IsNullOrEmpty(token) && NtlmClient.TryParseType2(token, out var challenge))
                {
                    var clientChallenge = RandomNumberGenerator.GetBytes(8);
                    var type3 = NtlmClient.CreateType3(config.ProxyUser, config.ProxyPassword, challenge,
                        DateTime.UtcNow.ToFileTimeUtc(), clientChallenge);
                    response = await SendConnectAsync(stream, host, port,
                        "NTLM " + Convert.ToBase64String(type3), ct);
                    if (response.Status == 200) return stream;
                }
            }
            else if (hasBasic || string.IsNullOrEmpty(response.Challenges.FirstOrDefault()))
            {
                var basic = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(config.ProxyUser + ":" + config.ProxyPassword));
                response = await SendConnectAsync(stream, host, port, "Basic " + basic, ct);
                if (response.Status == 200) return stream;
            }

            throw new InvalidOperationException("El proxy rechazó CONNECT: " + response.StatusLine);
        }
        catch
        {
            try { stream?.Dispose(); } catch { }
            try { tcp.Dispose(); } catch { }
            throw;
        }
    }

    private static async Task<ProxyResponse> SendConnectAsync(Stream stream, string host, int port,
        string? authorization, CancellationToken ct)
    {
        var request = new StringBuilder();
        request.Append("CONNECT ").Append(host).Append(':').Append(port).Append(" HTTP/1.1\r\n");
        request.Append("Host: ").Append(host).Append(':').Append(port).Append("\r\n");
        request.Append("Proxy-Connection: keep-alive\r\n");
        if (authorization is not null)
            request.Append("Proxy-Authorization: ").Append(authorization).Append("\r\n");
        request.Append("\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(request.ToString()), ct);
        return await ReadResponseAsync(stream, ct);
    }

    private static async Task<ProxyResponse> ReadResponseAsync(Stream stream, CancellationToken ct)
    {
        var statusLine = await ReadLineAsync(stream, ct);
        var status = ParseStatus(statusLine);
        var headers = new List<string>();

        while (true)
        {
            var line = await ReadLineAsync(stream, ct);
            if (line.Length == 0) break;
            headers.Add(line);
            if (headers.Count > 200) throw new IOException("Respuesta del proxy demasiado grande.");
        }

        var response = new ProxyResponse(status, statusLine, headers);
        await ConsumeBodyAsync(stream, response, ct);
        return response;
    }

    private static async Task ConsumeBodyAsync(Stream stream, ProxyResponse response, CancellationToken ct)
    {
        if (response.Status == 200) return;

        if (response.IsChunked)
        {
            while (true)
            {
                var line = await ReadLineAsync(stream, ct);
                var sizeText = line.Split(';')[0].Trim();
                if (!int.TryParse(sizeText, System.Globalization.NumberStyles.HexNumber, null, out var size) ||
                    size < 0 || size > 4_000_000)
                    return;
                if (size == 0)
                {
                    while ((await ReadLineAsync(stream, ct)).Length > 0) { }
                    return;
                }
                await ReadExactlyAsync(stream, size, ct);
                await ReadLineAsync(stream, ct);
            }
        }

        if (response.ContentLength is > 0 and <= 4_000_000)
            await ReadExactlyAsync(stream, response.ContentLength, ct);
    }

    private static async Task ReadExactlyAsync(Stream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[Math.Min(count, 8192)];
        var remaining = count;
        while (remaining > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), ct);
            if (read == 0) throw new IOException("El proxy cerró la conexión.");
            remaining -= read;
        }
    }

    private static async Task<string> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var builder = new StringBuilder();
        var one = new byte[1];
        var overflow = false;
        // Se consume la línea entera aunque sea larga: cortarla a 8192 dejaría el
        // resto en el flujo y desincronizaría las respuestas siguientes del proxy.
        while (true)
        {
            var read = await stream.ReadAsync(one, ct);
            if (read == 0) throw new IOException("El proxy cerró la conexión.");
            if (one[0] == (byte)'\n') break;
            if (one[0] == (byte)'\r') continue;
            if (builder.Length < 8192) builder.Append((char)one[0]);
            else overflow = true;
        }
        if (overflow) throw new IOException("Respuesta del proxy demasiado larga.");
        return builder.ToString();
    }

    private static int ParseStatus(string line)
    {
        var parts = line.Split(' ', 3);
        return parts.Length >= 2 && int.TryParse(parts[1], out var status) ? status : 0;
    }

    private static void EnableKeepAlive(TcpClient client)
    {
        try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); }
        catch { }
    }

    private sealed class ProxyResponse
    {
        public ProxyResponse(int status, string statusLine, List<string> headers)
        {
            Status = status;
            StatusLine = statusLine;
            Challenges = headers
                .Where(header => header.StartsWith("Proxy-Authenticate:", StringComparison.OrdinalIgnoreCase))
                .Select(header => header["Proxy-Authenticate:".Length..].Trim())
                .ToList();

            ContentLength = headers
                .Where(header => header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                .Select(header => int.TryParse(header["Content-Length:".Length..].Trim(), out var value) ? value : 0)
                .FirstOrDefault();

            IsChunked = headers.Any(header =>
                header.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) &&
                header.Contains("chunked", StringComparison.OrdinalIgnoreCase));
        }

        public int Status { get; }
        public string StatusLine { get; }
        public List<string> Challenges { get; }
        public int ContentLength { get; }
        public bool IsChunked { get; }

        public bool HasScheme(string scheme) =>
            Challenges.Any(challenge => challenge.Contains(scheme, StringComparison.OrdinalIgnoreCase));

        public string? SchemeToken(string scheme)
        {
            foreach (var challenge in Challenges)
            {
                var index = challenge.IndexOf(scheme, StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                var token = challenge[(index + scheme.Length)..].Trim();
                var comma = token.IndexOf(',');
                if (comma >= 0) token = token[..comma].Trim();
                return token;
            }
            return null;
        }
    }
}
