// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class PermissionTests
{
    [Fact]
    public async Task Denied_Permissions_Are_Enforced()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "midesk-perm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDirectory);

        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.DownloadDirectory, cfg.ApplyRemoteInput, cfg.ApplyRemoteClipboard);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DownloadDirectory = downloadDirectory;
            cfg.ApplyRemoteInput = false;
            cfg.ApplyRemoteClipboard = false;
            cfg.DefaultPermissions = new Permissions
            {
                Screen = false,
                Control = false,
                Clipboard = false,
                ClipboardFiles = false,
                FileManager = false,
                Sound = false,
                TcpTunnel = false,
                RemoteShell = false,
                Privacy = false,
                Restart = false,
                SysInfo = false,
                Sas = false,
                LockAccount = false
            };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            Assert.False(guest.Permissions.Screen);
            Assert.False(guest.Permissions.Control);
            Assert.False(guest.Permissions.Clipboard);
            Assert.False(guest.Permissions.FileManager);
            Assert.False(guest.Permissions.Sound);
            Assert.False(guest.Permissions.TcpTunnel);
            Assert.False(guest.Permissions.RemoteShell);

            var frames = 0;
            guest.FrameData += (_, _) => Interlocked.Increment(ref frames);
            await Task.Delay(1200, cts.Token);
            Assert.Equal(0, frames);

            var inputs = 0;
            host.InputReceived += _ => Interlocked.Increment(ref inputs);
            await guest.SendMove(0.5, 0.5);
            await Task.Delay(300, cts.Token);
            Assert.Equal(0, inputs);

            var clipboard = 0;
            host.ClipboardReceived += _ => Interlocked.Increment(ref clipboard);
            await guest.SendClipboard("no permitido");
            await Task.Delay(300, cts.Token);
            Assert.Equal(0, clipboard);

            var privacy = 0;
            host.PrivacyRequested += _ => Interlocked.Increment(ref privacy);
            await guest.SendPrivacy(true);
            await Task.Delay(300, cts.Token);
            Assert.Equal(0, privacy);

            var audioFormats = 0;
            guest.AudioFormatReceived += _ => Interlocked.Increment(ref audioFormats);
            await guest.SendAudioStart();
            await Task.Delay(300, cts.Token);
            Assert.Equal(0, audioFormats);

            var source = Path.Combine(Path.GetTempPath(), $"midesk-perm-{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(source, "x", cts.Token);
            await guest.SendFile(source);
            await Task.Delay(1000, cts.Token);
            Assert.Empty(Directory.GetFiles(downloadDirectory));

            var shell = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            guest.ShellOutput += text =>
            {
                if (text.Contains("no permitido", StringComparison.OrdinalIgnoreCase))
                    shell.TrySetResult(text);
            };
            await guest.SendShellStart("cmd");
            Assert.Contains("no permitido",
                await shell.Task.WaitAsync(TimeSpan.FromSeconds(5), cts.Token),
                StringComparison.OrdinalIgnoreCase);
            await guest.SendShellStop();

            var tunnelError = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            guest.TunnelError += (_, message) => tunnelError.TrySetResult(message);
            await guest.SendTunnelOpen("perm-test", "127.0.0.1", 65000);
            Assert.Contains("permiso",
                await tunnelError.Task.WaitAsync(TimeSpan.FromSeconds(5), cts.Token),
                StringComparison.OrdinalIgnoreCase);

            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DownloadDirectory = saved.DownloadDirectory;
            cfg.ApplyRemoteInput = saved.ApplyRemoteInput;
            cfg.ApplyRemoteClipboard = saved.ApplyRemoteClipboard;
            cfg.DefaultPermissions = savedPermissions;

            try { Directory.Delete(downloadDirectory, true); } catch { }
        }
    }

    [Fact]
    public async Task AccessMode_Never_Rejects()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "never";
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RemoteGuest.ConnectDirectAsync("127.0.0.1", port, SecureTransport.LocalFingerprint,
                    () => Task.FromResult<string?>("test1234"), null, cts.Token));

            Assert.Contains("no acepta", ex.Message, StringComparison.OrdinalIgnoreCase);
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

    [Fact]
    public async Task AccessMode_Visible_Rejects_When_Hidden()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "visible";
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg) { HostVisible = () => false };
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RemoteGuest.ConnectDirectAsync("127.0.0.1", port, SecureTransport.LocalFingerprint,
                    () => Task.FromResult<string?>("test1234"), null, cts.Token));

            Assert.Contains("no está visible", ex.Message, StringComparison.OrdinalIgnoreCase);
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
}
