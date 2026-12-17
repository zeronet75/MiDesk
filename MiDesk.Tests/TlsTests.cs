// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class TlsTests
{
    private const X509KeyStorageFlags KeyFlags =
        X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable;

    [Fact]
    public void Fingerprint_Is_Stable_And_Normalized()
    {
        var fingerprint = SecureTransport.LocalFingerprint;
        Assert.True(SecureTransport.IsValidFingerprint(fingerprint));
        Assert.Equal(fingerprint, SecureTransport.NormalizeFingerprint(fingerprint.ToUpperInvariant()));
        Assert.False(SecureTransport.IsValidFingerprint(""));
        Assert.False(SecureTransport.IsValidFingerprint("abc"));
    }

    [Fact]
    public async Task Correct_Fingerprint_Completes_Handshake_And_Echoes()
    {
        var cert = SecureTransport.Certificate;
        var (listener, port, serverTask) = StartEchoServer(cert);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var ssl = await SecureTransport.ClientAsync(
                tcp.GetStream(), SecureTransport.Fingerprint(cert), cts.Token);

            await ssl.WriteAsync(new byte[] { 0x2A });
            var response = new byte[1];
            await ssl.ReadExactlyAsync(response, cts.Token);

            Assert.Equal(0x2A, response[0]);
            ssl.Dispose();
        }
        finally
        {
            listener.Stop();
            await IgnoreAsync(serverTask);
        }
    }

    [Fact]
    public async Task Wrong_Fingerprint_Is_Rejected_With_Clear_Message()
    {
        var cert = SecureTransport.Certificate;
        var (listener, port, serverTask) = StartEchoServer(cert);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var wrong = new string('0', 64);
            Assert.NotEqual(wrong, SecureTransport.Fingerprint(cert));

            var ex = await Assert.ThrowsAsync<AuthenticationException>(() =>
                SecureTransport.ClientAsync(tcp.GetStream(), wrong, cts.Token));

            Assert.Contains("no coincide", ex.Message);
        }
        finally
        {
            listener.Stop();
            await IgnoreAsync(serverTask);
        }
    }

    [Fact]
    public async Task Expired_Certificate_Is_Rejected()
    {
        using var expired = MakeCertificate(DateTimeOffset.Now.AddYears(-2), DateTimeOffset.Now.AddYears(-1));
        var (listener, port, serverTask) = StartEchoServer(expired);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var ex = await Assert.ThrowsAsync<AuthenticationException>(() =>
                SecureTransport.ClientAsync(tcp.GetStream(), SecureTransport.Fingerprint(expired), cts.Token));

            Assert.Contains("no es válido", ex.Message);
        }
        finally
        {
            listener.Stop();
            await IgnoreAsync(serverTask);
        }
    }

    [Fact]
    public async Task Handshake_Timeout_Is_Enforced()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // esperado
            }
        });

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                SecureTransport.ClientAsync(tcp.GetStream(), new string('a', 64), cts.Token));
        }
        finally
        {
            listener.Stop();
            await IgnoreAsync(serverTask);
        }
    }

    [Fact]
    public async Task Plain_Tcp_Host_Is_Rejected()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                await client.GetStream().WriteAsync("HELLO\n"u8.ToArray());
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // esperado
            }
        });

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            var ex = await Record.ExceptionAsync(() =>
                SecureTransport.ClientAsync(tcp.GetStream(), SecureTransport.LocalFingerprint, cts.Token));

            Assert.NotNull(ex);
            Assert.IsNotType<OperationCanceledException>(ex);
        }
        finally
        {
            listener.Stop();
            await IgnoreAsync(serverTask);
        }
    }

    private static (TcpListener Listener, int Port, Task ServerTask) StartEchoServer(X509Certificate2 cert)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var task = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var ssl = new SslStream(client.GetStream(), false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                });

                var buffer = new byte[256];
                int read;
                while ((read = await ssl.ReadAsync(buffer)) > 0)
                    await ssl.WriteAsync(buffer.AsMemory(0, read));
            }
            catch
            {
                // el cliente puede abortar en las pruebas negativas
            }
        });

        return (listener, port, task);
    }

    [Fact]
    public async Task Missing_Or_Invalid_Fingerprint_Is_Rejected()
    {
        using var stream = new MemoryStream();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SecureTransport.ClientAsync(stream, "", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SecureTransport.ClientAsync(stream, "abc", CancellationToken.None));
    }

    [Fact]
    public async Task Wrong_Name_Certificate_Is_Rejected()
    {
        using var other = MakeCertificate(
            DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1), "CN=OtroEquipo");

        var (listener, port, serverTask) = StartEchoServer(other);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            await Assert.ThrowsAsync<AuthenticationException>(() =>
                SecureTransport.ClientAsync(tcp.GetStream(), SecureTransport.Fingerprint(other), cts.Token));
        }
        finally
        {
            listener.Stop();
            await IgnoreAsync(serverTask);
        }
    }

    [Fact]
    public async Task Host_Rejects_Plaintext_Client()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var buffer = new byte[1];
            var read = await stream.ReadAsync(buffer, cts.Token);
            Assert.Equal(0, read);
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static X509Certificate2 MakeCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter,
        string subject = "CN=MiDesk")
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

        var cert = request.CreateSelfSigned(notBefore, notAfter);
        var pfx = cert.Export(X509ContentType.Pfx);
        var path = Path.Combine(Path.GetTempPath(), $"midesk-test-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, pfx);
        try
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, null, KeyFlags);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static async Task IgnoreAsync(Task task)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { }
    }
}
