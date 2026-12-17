// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class SessionTests
{
    [Fact]
    public async Task Full_Session_Over_Tls_Transfers_Input_Chat_Clipboard_File_And_Bye()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDir = Path.Combine(Path.GetTempPath(), "midesk-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDir);

        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode,
            cfg.PasswordHash, cfg.PasswordSalt, cfg.ApplyRemoteInput,
            cfg.ApplyRemoteClipboard, cfg.DownloadDirectory,
            cfg.TwoFactorEnabled, cfg.TwoFactorSecret);
        var privacyDefault = cfg.DefaultPermissions.Privacy;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.ApplyRemoteInput = false;
            cfg.ApplyRemoteClipboard = false;
            cfg.DownloadDirectory = downloadDir;
            cfg.TwoFactorEnabled = false;
            cfg.DefaultPermissions.Privacy = true;
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            var frame = NewSignal<bool>();
            var input = NewSignal<InputEvent>();
            var chat = NewSignal<string>();
            var clipboard = NewSignal<string>();
            var closed = NewSignal<bool>();

            host.InputReceived += value => input.TrySetResult(value);
            host.ChatReceived += value => chat.TrySetResult(value);
            host.ClipboardReceived += value => clipboard.TrySetResult(value);
            host.SessionClosed += () => closed.TrySetResult(true);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            Assert.Equal(cfg.Id, guest.HostId);
            Assert.True(guest.Permissions.Control);
            guest.FrameData += (_, _) => frame.TrySetResult(true);

            await frame.Task.WaitAsync(TimeSpan.FromSeconds(20), cts.Token);

            await guest.SendMove(0.25, 0.75);
            var inputEvent = await input.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
            Assert.Equal("move", inputEvent.Kind);
            Assert.Equal(0.25, inputEvent.X, 3);
            Assert.Equal(0.75, inputEvent.Y, 3);

            await guest.SendChat("hola desde la prueba");
            Assert.Equal("hola desde la prueba",
                await chat.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token));

            await guest.SendClipboard("texto portapapeles");
            Assert.Equal("texto portapapeles",
                await clipboard.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token));

            // Host -> invitado: chat y portapapeles del host.
            var hostChat = NewSignal<string>();
            var hostClipboard = NewSignal<string>();
            guest.ChatReceived += value => hostChat.TrySetResult(value);
            guest.ClipboardReceived += value => hostClipboard.TrySetResult(value);

            var sessionDeadline = DateTime.UtcNow.AddSeconds(5);
            while (host.ActiveSession is null && DateTime.UtcNow < sessionDeadline)
                await Task.Delay(50, cts.Token);

            Assert.NotNull(host.ActiveSession);
            await host.ActiveSession!.SendChatAsync("desde el host");
            Assert.Equal("desde el host",
                await hostChat.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token));

            await host.ActiveSession.SendClipboardAsync("clip del host");
            Assert.Equal("clip del host",
                await hostClipboard.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token));

            // Modo privacidad (permiso concedido): el host recibe el cambio.
            var privacyOn = NewSignal<bool>();
            var privacyOff = NewSignal<bool>();
            host.PrivacyRequested += enabled =>
            {
                if (enabled) privacyOn.TrySetResult(true);
                else privacyOff.TrySetResult(true);
            };

            await guest.SendPrivacy(true);
            await privacyOn.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
            await guest.SendPrivacy(false);
            await privacyOff.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

            var source = Path.Combine(Path.GetTempPath(), $"midesk-send-{Guid.NewGuid():N}.txt");
            var content = "contenido " + Guid.NewGuid();
            await File.WriteAllTextAsync(source, content, cts.Token);
            await guest.SendFile(source);

            var expected = Path.Combine(downloadDir, Path.GetFileName(source));
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!File.Exists(expected) && DateTime.UtcNow < deadline)
                await Task.Delay(100, cts.Token);

            Assert.True(File.Exists(expected), "El archivo no llegó al host.");

            // El host mantiene el archivo abierto mientras escribe: reintentar la lectura.
            string received = "";
            var readDeadline = DateTime.UtcNow.AddSeconds(15);
            while (true)
            {
                try
                {
                    received = await File.ReadAllTextAsync(expected, cts.Token);
                    break;
                }
                catch (IOException) when (DateTime.UtcNow < readDeadline)
                {
                    await Task.Delay(100, cts.Token);
                }
            }

            Assert.Equal(content, received);

            await guest.Bye();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.ApplyRemoteInput = saved.ApplyRemoteInput;
            cfg.ApplyRemoteClipboard = saved.ApplyRemoteClipboard;
            cfg.DownloadDirectory = saved.DownloadDirectory;
            cfg.TwoFactorEnabled = saved.TwoFactorEnabled;
            cfg.TwoFactorSecret = saved.TwoFactorSecret;
            cfg.DefaultPermissions.Privacy = privacyDefault;

            try { Directory.Delete(downloadDir, true); } catch { }
        }
    }

    [Fact]
    public async Task TwoFactor_Valid_Code_Connects_And_Wrong_Code_Is_Rejected()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.TwoFactorEnabled, cfg.TwoFactorSecret);

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.TwoFactorEnabled = true;
            cfg.TwoFactorSecret = TotpService.NewSecret();
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));

            var wrong = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RemoteGuest.ConnectDirectAsync("127.0.0.1", port, SecureTransport.LocalFingerprint,
                    () => Task.FromResult<string?>("test1234"),
                    () => Task.FromResult<string?>("000000"), cts.Token));
            Assert.Contains("2FA", wrong.Message);

            await using var guest = await RemoteGuest.ConnectDirectAsync("127.0.0.1", port,
                SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"),
                () => Task.FromResult<string?>(TotpService.Compute(cfg.TwoFactorSecret, DateTime.UtcNow)),
                cts.Token);

            Assert.Equal(cfg.Id, guest.HostId);
            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.TwoFactorEnabled = saved.TwoFactorEnabled;
            cfg.TwoFactorSecret = saved.TwoFactorSecret;
        }
    }

    private static TaskCompletionSource<T> NewSignal<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

