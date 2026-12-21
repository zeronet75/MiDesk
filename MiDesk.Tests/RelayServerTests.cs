// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using MiDesk.Services;

namespace MiDesk.Tests;

/// <summary>
/// Pruebas contra el relay real (MiDesk.Relay arrancado como proceso en un puerto
/// efímero): prueba de identidad por nonce, rechazo de huella distinta, protección
/// del ID registrado, normalización de «-» y validación de los campos del REG.
/// </summary>
public sealed class RelayServerTests : IClassFixture<RelayServerFixture>
{
    private readonly RelayServerFixture _fixture;

    public RelayServerTests(RelayServerFixture fixture) => _fixture = fixture;

    private int Port => _fixture.Relay.Port;

    [Fact]
    public async Task Reg_With_Certificate_Proof_Is_Accepted_And_Online()
    {
        var id = UniqueId();
        using var control = await ConnectAsync();
        var stream = control.GetStream();

        await WriteLineAsync(stream, RegLine(id, SecureTransport.LocalFingerprint, 0, "-", "-",
            SecureTransport.PublicCertificateBase64));
        var challenge = await ReadLineAsync(stream);
        Assert.NotNull(challenge);
        Assert.StartsWith("NONCE ", challenge);
        var nonce = Convert.FromBase64String(challenge[6..]);
        await WriteLineAsync(stream, "PROOF " + Convert.ToBase64String(SecureTransport.Sign(nonce)));
        Assert.Equal("OK", await ReadLineAsync(stream));

        using var query = await ConnectAsync();
        await WriteLineAsync(query.GetStream(), "ONLINE " + id);
        Assert.Equal("ONLINE 1", await ReadLineAsync(query.GetStream()));
    }

    [Fact]
    public async Task Reg_With_Wrong_Proof_Is_Rejected()
    {
        using var control = await ConnectAsync();
        var stream = control.GetStream();
        await WriteLineAsync(stream, RegLine(UniqueId(), SecureTransport.LocalFingerprint, 0, "-", "-",
            SecureTransport.PublicCertificateBase64));
        Assert.StartsWith("NONCE ", await ReadLineAsync(stream));

        await WriteLineAsync(stream, "PROOF " + Convert.ToBase64String(RandomNumberGenerator.GetBytes(256)));
        Assert.Equal("ERROR proof", await ReadLineAsync(stream));
        Assert.Null(await ReadLineAsync(stream));
    }

    [Fact]
    public async Task Reg_Renewal_Without_Proof_Is_Rejected()
    {
        var id = UniqueId();
        using var control = await ConnectAsync();
        var stream = control.GetStream();
        await WriteLineAsync(stream, RegLine(id, SecureTransport.LocalFingerprint, 0, "-", "-",
            SecureTransport.PublicCertificateBase64));
        var challenge = await ReadLineAsync(stream);
        var nonce = Convert.FromBase64String(challenge![6..]);
        await WriteLineAsync(stream, "PROOF " + Convert.ToBase64String(SecureTransport.Sign(nonce)));
        Assert.Equal("OK", await ReadLineAsync(stream));

        // Sin el 7o campo (certificado) el relay no debe dejar renovar un ID ya registrado.
        using var renew = await ConnectAsync();
        await WriteLineAsync(renew.GetStream(), RegLine(id, SecureTransport.LocalFingerprint, 0, "-", "-"));
        Assert.Equal("ERROR proof required", await ReadLineAsync(renew.GetStream()));
    }

    [Fact]
    public async Task Reg_With_Different_Fingerprint_Is_Rejected()
    {
        var id = UniqueId();
        using var control = await ConnectAsync();
        var stream = control.GetStream();
        await WriteLineAsync(stream, RegLine(id, SecureTransport.LocalFingerprint, 0, "-", "-",
            SecureTransport.PublicCertificateBase64));
        var challenge = await ReadLineAsync(stream);
        var nonce = Convert.FromBase64String(challenge![6..]);
        await WriteLineAsync(stream, "PROOF " + Convert.ToBase64String(SecureTransport.Sign(nonce)));
        Assert.Equal("OK", await ReadLineAsync(stream));

        // Otro equipo con otra identidad intenta ocupar el mismo ID (prueba válida).
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=MiDesk-Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var other = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var otherDer = other.Export(X509ContentType.Cert);
        var otherFp = Convert.ToHexString(SHA256.HashData(otherDer)).ToLowerInvariant();

        using var intruder = await ConnectAsync();
        var intruderStream = intruder.GetStream();
        await WriteLineAsync(intruderStream, RegLine(id, otherFp, 0, "-", "-", Convert.ToBase64String(otherDer)));
        var otherNonce = Convert.FromBase64String((await ReadLineAsync(intruderStream))![6..]);
        var signature = other.GetRSAPrivateKey()!.SignData(otherNonce, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        await WriteLineAsync(intruderStream, "PROOF " + Convert.ToBase64String(signature));

        Assert.Equal("ERROR fingerprint", await ReadLineAsync(intruderStream));
        using var query = await ConnectAsync();
        await WriteLineAsync(query.GetStream(), "ONLINE " + id);
        Assert.Equal("ONLINE 1", await ReadLineAsync(query.GetStream()));
    }

    [Fact]
    public async Task Reg_Dash_Fields_Are_Normalized_And_Candidates_Report_Observed_Ip()
    {
        var id = UniqueId();
        using var control = await ConnectAsync();
        var stream = control.GetStream();
        await WriteLineAsync(stream, RegLine(id, SecureTransport.LocalFingerprint, 7075, "-", "-"));
        Assert.Equal("OK", await ReadLineAsync(stream));

        using var query = await ConnectAsync();
        await WriteLineAsync(query.GetStream(), "CANDIDATES " + id);
        var line = await ReadLineAsync(query.GetStream());
        Assert.NotNull(line);
        Assert.StartsWith("CANDIDATES ", line);
        Assert.DoesNotContain(" -", line);
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(SecureTransport.LocalFingerprint, parts[1]);
        Assert.Equal("127.0.0.1", parts[2]); // IP observada al no anunciar ninguna
        Assert.Equal("7075", parts[3]);
        // LanIp vacío: hueco entre el puerto y el puerto repetido de la LAN.
        Assert.Contains("7075  7075", line);
    }

    [Fact]
    public async Task UdpInfo_Is_Published_In_Candidates()
    {
        var id = UniqueId();
        using var control = await ConnectAsync();
        var stream = control.GetStream();
        await WriteLineAsync(stream, RegLine(id, SecureTransport.LocalFingerprint, 7075, "-", "-"));
        Assert.Equal("OK", await ReadLineAsync(stream));
        await WriteLineAsync(stream, "UDPINFO 1.2.3.4 5000 4000");
        await Task.Delay(300);

        using var query = await ConnectAsync();
        await WriteLineAsync(query.GetStream(), "CANDIDATES " + id);
        var line = await ReadLineAsync(query.GetStream());
        Assert.NotNull(line);
        Assert.EndsWith(" 1.2.3.4 5000 4000", line);
    }

    [Theory]
    [InlineData("..", null, "0", "-", "-")]                    // ID inseguro
    [InlineData("valid", "no-es-huella", "0", "-", "-")]        // huella inválida
    [InlineData("valid", null, "70000", "-", "-")]              // puerto fuera de rango
    [InlineData("valid", null, "0", "no-es-ip", "-")]           // LAN inválida
    [InlineData("valid", null, "0", "-", "no-es-ip")]           // IP anunciada inválida
    public async Task Reg_Rejects_Invalid_Fields_Without_Answer(string idPart, string? fingerprint,
        string port, string lan, string advertised)
    {
        var id = idPart == "valid" ? UniqueId() : idPart;
        using var client = await ConnectAsync();
        await WriteLineAsync(client.GetStream(),
            RegLine(id, fingerprint ?? SecureTransport.LocalFingerprint,
                int.Parse(port, System.Globalization.CultureInfo.InvariantCulture), lan, advertised));
        Assert.Null(await ReadLineAsync(client.GetStream()));
    }

    [Fact]
    public async Task Reg_With_Too_Many_Fields_Is_Rejected()
    {
        using var client = await ConnectAsync();
        await WriteLineAsync(client.GetStream(),
            RegLine(UniqueId(), SecureTransport.LocalFingerprint, 0, "-", "-") + " extra1 extra2");
        Assert.Null(await ReadLineAsync(client.GetStream()));
    }

    [Fact]
    public async Task Two_Pairs_Work_Simultaneously_Without_Crossing()
    {
        // Dos equipos registrados a la vez y dos emparejamientos concurrentes:
        // los datos de cada par deben llegar solo a su pareja.
        var (idA, ctrlA) = await RegisterClassicAsync();
        var (idB, ctrlB) = await RegisterClassicAsync();
        using var _ = ctrlA;
        using var __ = ctrlB;

        var (tokenA, fpA) = await ConnectToAsync(idA, ctrlA);
        var (tokenB, fpB) = await ConnectToAsync(idB, ctrlB);
        Assert.NotEqual(tokenA, tokenB);
        Assert.Equal(SecureTransport.LocalFingerprint, fpA);
        Assert.Equal(SecureTransport.LocalFingerprint, fpB);

        using var a1 = await PairAsync(tokenA);
        using var a2 = await PairAsync(tokenA);
        using var b1 = await PairAsync(tokenB);
        using var b2 = await PairAsync(tokenB);

        var exchangeA = ExchangeAsync(a1.GetStream(), a2.GetStream(), "A-1", "A-2");
        var exchangeB = ExchangeAsync(b1.GetStream(), b2.GetStream(), "B-1", "B-2");
        await Task.WhenAll(exchangeA, exchangeB).WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task ExchangeAsync(Stream from, Stream to, string first, string second)
    {
        await WriteLineAsync(from, first);
        Assert.Equal(first, await ReadLineAsync(to));
        await WriteLineAsync(to, second);
        Assert.Equal(second, await ReadLineAsync(from));
    }

    [Fact]
    public async Task Invite_From_A_Registered_Device_Is_Delivered()
    {
        var (fromId, fromControl) = await RegisterClassicAsync();
        var (toId, toControl) = await RegisterClassicAsync();
        using var _ = fromControl;
        using var __ = toControl;

        using var sender = await ConnectAsync();
        await WriteLineAsync(sender.GetStream(), $"INVITE {fromId} {toId} alias hola");
        Assert.Equal("SENT", await ReadLineAsync(sender.GetStream()));

        var line = await ReadLineAsync(toControl.GetStream());
        Assert.NotNull(line);
        Assert.StartsWith($"INVITE {fromId}", line);
    }

    [Fact]
    public async Task Invite_Requires_The_Sender_To_Be_Registered()
    {
        var (toId, toControl) = await RegisterClassicAsync();
        using var __ = toControl;

        // Sin una conexión de control registrada con ese ID no se invita en su nombre.
        var fromId = UniqueId();
        using (var impostor = await ConnectAsync())
        {
            await WriteLineAsync(impostor.GetStream(), $"INVITE {fromId} {toId} alias hola");
            Assert.Equal("DENIED", await ReadLineAsync(impostor.GetStream()));
        }

        // Y nada llega al destino.
        await Assert.ThrowsAsync<TimeoutException>(() => ReadLineAsync(toControl.GetStream(), 700));
    }

    private async Task<(string Id, TcpClient Control)> RegisterClassicAsync()
    {
        var id = UniqueId();
        var control = await ConnectAsync();
        await WriteLineAsync(control.GetStream(), RegLine(id, SecureTransport.LocalFingerprint, 7075, "-", "-"));
        Assert.Equal("OK", await ReadLineAsync(control.GetStream()));
        return (id, control);
    }

    private async Task<(string Token, string Fingerprint)> ConnectToAsync(string id, TcpClient control)
    {
        using var client = await ConnectAsync();
        await WriteLineAsync(client.GetStream(), "CONNECT " + id);
        var ring = await ReadLineAsync(control.GetStream());
        var paired = await ReadLineAsync(client.GetStream());
        Assert.NotNull(ring);
        Assert.NotNull(paired);
        Assert.StartsWith("RING ", ring);
        var token = ring[5..];
        var parts = paired.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("PAIRED", parts[0]);
        Assert.Equal(token, parts[1]);
        return (token, parts[2]);
    }

    private async Task<TcpClient> PairAsync(string token)
    {
        var client = await ConnectAsync();
        await WriteLineAsync(client.GetStream(), "PAIR " + token);
        return client;
    }

    private static string RegLine(string id, string fingerprint, int port, string lan, string advertised,
        string? cert = null) =>
        $"REG {id} {fingerprint} {port} {lan} {advertised}" + (cert is null ? "" : " " + cert);

    private static string UniqueId() => "t" + Guid.NewGuid().ToString("N")[..12];

    private async Task<TcpClient> ConnectAsync()
    {
        var client = new TcpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(IPAddress.Loopback, Port, cts.Token);
        return client;
    }

    private static async Task WriteLineAsync(Stream stream, string line)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        await stream.FlushAsync();
    }

    private static async Task<string?> ReadLineAsync(Stream stream, int timeoutMs = 8000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        var text = new StringBuilder();
        var one = new byte[1];
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(one, cts.Token);
                if (read == 0) return text.Length > 0 ? text.ToString() : null;
                if (one[0] == (byte)'\n') return text.ToString();
                if (one[0] != (byte)'\r') text.Append((char)one[0]);
            }
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("El relay no respondió a tiempo. Recibido: " + text);
        }
    }
}

/// <summary>Arranca el relay real una vez por clase de tests y lo comparte.</summary>
public sealed class RelayServerFixture : IAsyncLifetime
{
    public RelayProcess Relay { get; private set; } = null!;

    public async Task InitializeAsync() => Relay = await RelayProcess.StartAsync();

    public async Task DisposeAsync() => await Relay.DisposeAsync();
}

/// <summary>Proceso MiDesk.Relay en un puerto efímero; el puerto se lee de su salida.</summary>
public sealed class RelayProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task _stdoutDrain;
    private readonly Task _stderrDrain;

    private RelayProcess(Process process, int port, Task stdoutDrain, Task stderrDrain)
    {
        _process = process;
        Port = port;
        _stdoutDrain = stdoutDrain;
        _stderrDrain = stderrDrain;
    }

    public int Port { get; }

    public static async Task<RelayProcess> StartAsync()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "MiDesk.Relay.exe");
        Assert.True(File.Exists(exe), $"No se encontró el relay compilado en {exe}");
        var start = new ProcessStartInfo(exe, "0")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo arrancar el relay.");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var port = 0;
            while (port == 0)
            {
                var line = await process.StandardOutput.ReadLineAsync(cts.Token);
                if (line is null)
                    throw new InvalidOperationException(
                        "El relay terminó antes de escuchar: " + await process.StandardError.ReadToEndAsync(cts.Token));
                var match = Regex.Match(line, @"Escuchando en 0\.0\.0\.0:(\d+)");
                if (match.Success) port = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            var stdoutDrain = Task.Run(async () =>
            {
                try { while (await process.StandardOutput.ReadLineAsync() is not null) { } } catch { }
            });
            var stderrDrain = Task.Run(async () =>
            {
                try { await process.StandardError.ReadToEndAsync(); } catch { }
            });
            return new RelayProcess(process, port, stdoutDrain, stderrDrain);
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            process.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
        try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        try { await Task.WhenAll(_stdoutDrain, _stderrDrain).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        _process.Dispose();
    }
}
