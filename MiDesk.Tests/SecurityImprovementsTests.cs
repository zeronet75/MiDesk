// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class SecurityImprovementsTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task TrustedId_With_Password_AutoAccepts_Without_Incoming_Prompt()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode,
            cfg.PasswordHash, cfg.PasswordSalt, cfg.TrustedIds, cfg.Id);
        var incomingCalled = false;

        try
        {
            cfg.Id = "123456789";
            cfg.ListenPort = port;
            cfg.Unattended = false;
            cfg.AccessMode = "always";
            IdentityService.SetPassword(cfg, "clave-de-prueba");
            cfg.TrustedIds = cfg.Id; // el invitado usa el mismo ID en la prueba

            await using var host = new RemoteHost(cfg);
            host.Incoming += request =>
            {
                incomingCalled = true;
                request.Reject();
            };
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("clave-de-prueba"), null, cts.Token);

            Assert.False(incomingCalled, "un ID de confianza con contraseña no debe mostrar ventana de aceptación");
            Assert.True(guest.Permissions.Screen);
            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.TrustedIds = saved.TrustedIds;
            cfg.Id = saved.Id;
        }
    }

    [Fact]
    public async Task WrongPassword_Blocks_AfterFiveFailures()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode,
            cfg.PasswordHash, cfg.PasswordSalt, cfg.TrustedIds);

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.TrustedIds = "";
            IdentityService.SetPassword(cfg, "correcta123");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            for (var i = 0; i < 5; i++)
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    RemoteGuest.ConnectDirectAsync("127.0.0.1", port, SecureTransport.LocalFingerprint,
                        () => Task.FromResult<string?>("incorrecta"), null, cts.Token));
                Assert.Contains("incorrecta", ex.Message, StringComparison.OrdinalIgnoreCase);
            }

            var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RemoteGuest.ConnectDirectAsync("127.0.0.1", port, SecureTransport.LocalFingerprint,
                    () => Task.FromResult<string?>("correcta123"), null, cts.Token));
            Assert.Contains("demasiados", blocked.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.TrustedIds = saved.TrustedIds;
        }
    }

    [Fact]
    public async Task Cancelling_FileTransfer_DeletesPartial_And_KeepsSessionAlive()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "midesk-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDirectory);
        var source = Path.Combine(Path.GetTempPath(), $"midesk-big-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(source, new byte[8 * 1024 * 1024]);

        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode,
            cfg.PasswordHash, cfg.PasswordSalt, cfg.DownloadDirectory);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DownloadDirectory = downloadDirectory;
            cfg.DefaultPermissions = new Permissions { FileManager = true };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            var hostChat = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.ChatReceived += text => hostChat.TrySetResult(text);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            RemoteGuest? guest = null;
            guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);
            await using (guest)
            {
                guest.FileProgress += info =>
                {
                    if (!info.Incoming && !info.Done && info.Transferred > 0)
                        guest.CancelFileTransfer();
                };

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => guest.SendFile(source));

                // El host procesa file_cancel antes que el chat siguiente: si llega el chat,
                // el parcial ya debe estar borrado y el stream sigue sano.
                await guest.SendChat("sigo activo");
                var chat = await hostChat.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
                Assert.Equal("sigo activo", chat);
                Assert.Empty(Directory.GetFiles(downloadDirectory));
            }
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DownloadDirectory = saved.DownloadDirectory;
            cfg.DefaultPermissions = savedPermissions;

            try { File.Delete(source); } catch { }
            try { Directory.Delete(downloadDirectory, true); } catch { }
        }
    }
}
