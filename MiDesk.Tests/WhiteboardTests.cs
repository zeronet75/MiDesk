// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class WhiteboardTests
{
    [Fact]
    public async Task Whiteboard_Stroke_Is_Routed_With_Permission()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DefaultPermissions = new Permissions { Whiteboard = true };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = new TaskCompletionSource<WhiteboardStroke>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.WhiteboardStrokeReceived += stroke => received.TrySetResult(stroke);

            var points = new[] { new[] { 0.1, 0.2 }, new[] { 0.3, 0.4 } };
            await guest.SendWhiteboardStroke(new WhiteboardStroke
            {
                Points = points,
                Color = "#E5484D",
                Width = 2
            });

            var stroke = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
            Assert.Equal(2, stroke.Points.Length);
            Assert.Equal(0.1, stroke.Points[0][0], 3);
            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DefaultPermissions = savedPermissions;
        }
    }

    [Fact]
    public async Task Whiteboard_Stroke_Denied_Without_Permission()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash, cfg.PasswordSalt);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DefaultPermissions = new Permissions { Whiteboard = false };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = 0;
            host.WhiteboardStrokeReceived += _ => Interlocked.Increment(ref received);

            var points = new[] { new[] { 0.1, 0.1 }, new[] { 0.2, 0.2 } };
            await guest.SendWhiteboardStroke(new WhiteboardStroke { Points = points });
            await Task.Delay(500, cts.Token);

            Assert.Equal(0, received);
            await guest.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DefaultPermissions = savedPermissions;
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
