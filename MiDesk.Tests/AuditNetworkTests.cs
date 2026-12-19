// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class AuditNetworkTests
{
    [Fact]
    public async Task Discovery_DiscoverAsync_Collects_Valid_Responses()
    {
        var port = FreeUdpPort();
        var config = new AppConfig
        {
            Id = "123456789",
            Alias = "Equipo local",
            DiscoveryPort = port,
            ListenPort = 7070
        };
        await using var discovery = new DiscoveryService(config);
        discovery.Start();
        await Task.Delay(150);

        using var sender = new UdpClient();
        var fingerprint = new string('a', 64);
        var peerId = "987654321";
        var bad = Encoding.UTF8.GetBytes($"MIDESK_HERE {peerId} Malo no-es-puerto {fingerprint}");
        await sender.SendAsync(bad, new IPEndPoint(IPAddress.Loopback, port));
        await Task.Delay(100);
        Assert.DoesNotContain(discovery.Peers, p => p.Id == peerId);

        var discover = discovery.DiscoverAsync(TimeSpan.FromMilliseconds(700));
        await Task.Delay(150);
        var good = Encoding.UTF8.GetBytes($"MIDESK_HERE {peerId} Alias 7070 {fingerprint}");
        await sender.SendAsync(good, new IPEndPoint(IPAddress.Loopback, port));

        Assert.Equal(1, await discover.WaitAsync(TimeSpan.FromSeconds(5)));
        var peer = discovery.Peers.Single(p => p.Id == peerId);
        Assert.Equal("127.0.0.1", peer.Address);
        Assert.Equal(7070, peer.Port);
        Assert.Equal(fingerprint, peer.Fingerprint);
    }

    [Fact]
    public async Task RelayClient_Handles_Large_News_And_Long_Invitation()
    {
        var newsListener = new TcpListener(IPAddress.Loopback, 0);
        newsListener.Start();
        var newsPort = ((IPEndPoint)newsListener.LocalEndpoint).Port;
        var json = "[\"" + new string('x', 200_000) + "\"]";
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        var newsServer = Task.Run(async () =>
        {
            try
            {
                using var client = await newsListener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                _ = await ReadLineAsync(stream, 1024);
                await stream.WriteAsync(Encoding.UTF8.GetBytes("NEWS " + payload + "\n"));
                await Task.Delay(100);
            }
            catch { }
        });

        var inviteListener = new TcpListener(IPAddress.Loopback, 0);
        inviteListener.Start();
        var invitePort = ((IPEndPoint)inviteListener.LocalEndpoint).Port;
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inviteServer = Task.Run(async () =>
        {
            try
            {
                using var client = await inviteListener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                received.TrySetResult(await ReadLineAsync(stream, 64 * 1024));
                await stream.WriteAsync("SENT\n"u8.ToArray());
                await Task.Delay(100);
            }
            catch { }
        });

        var cfg = ConfigStore.Config;
        var saved = (cfg.RelayHost, cfg.RelayPort);
        try
        {
            cfg.RelayHost = "127.0.0.1";
            cfg.RelayPort = newsPort;
            await using var relay = new RelayClient(cfg, (_, _) => Task.CompletedTask);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var raw = await relay.GetNewsJsonAsync(cts.Token);
            Assert.Equal(json, raw);

            cfg.RelayPort = invitePort;
            var text = new string('z', 3100);
            var ok = await relay.SendInvitationAsync("111111111", "222222222", "Equipo", text, cts.Token);
            Assert.True(ok);
            var line = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(line.Length > 4096);
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("INVITE", parts[0]);
            Assert.Equal(text, Encoding.UTF8.GetString(Convert.FromBase64String(parts[4])));
        }
        finally
        {
            cfg.RelayHost = saved.RelayHost;
            cfg.RelayPort = saved.RelayPort;
            newsListener.Stop();
            inviteListener.Stop();
            try { await newsServer.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            try { await inviteServer.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    [Fact]
    public async Task RemoteGuest_ConnectStream_Failure_Disposes_Stream()
    {
        var tracked = new TrackingStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<Exception>(() =>
            RemoteGuest.ConnectStreamAsync(tracked, new string('0', 64),
                () => Task.FromResult<string?>(null), null, cts.Token));
        Assert.True(tracked.Disposed);
    }

    [Fact]
    public async Task RemoteHost_Rejects_Giant_Hello_Header_Before_Auth()
    {
        var cfg = ConfigStore.Config;
        var port = FreeTcpPort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.TwoFactorEnabled, cfg.TrustedIds);
        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.PasswordHash = "";
            cfg.PasswordSalt = "";
            cfg.TwoFactorEnabled = false;
            cfg.TrustedIds = "";

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            using var ssl = await SecureTransport.ClientAsync(tcp.GetStream(),
                SecureTransport.LocalFingerprint, cts.Token);

            var header = new byte[8];
            BitConverter.TryWriteBytes(header.AsSpan(0, 4), 2);
            BitConverter.TryWriteBytes(header.AsSpan(4, 4), 64_000_000);
            await ssl.WriteAsync(header, cts.Token);

            var buffer = new byte[1];
            var read = -1;
            try
            {
                read = await ssl.ReadAsync(buffer, cts.Token);
            }
            catch (IOException)
            {
                read = 0;
            }
            catch (AuthenticationException)
            {
                read = 0;
            }
            Assert.Equal(0, read);
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.TwoFactorEnabled = saved.TwoFactorEnabled;
            cfg.TrustedIds = saved.TrustedIds;
        }
    }

    [Fact]
    public async Task RemoteGuest_DisposeAsync_Does_Not_Hang_With_Blocking_Write()
    {
        using var responses = new MemoryStream();
        await Protocol.SendAsync(responses, "challenge",
            new ChallengeInfo { Salt = "x", NeedPassword = false });
        await Protocol.SendAsync(responses, "accepted",
            new AcceptedInfo { Permissions = new Permissions(), Id = "123456789", Name = "Host" });

        var stream = new HandshakeBlockingStream(responses.ToArray());
        var guest = new RemoteGuest();
        using var attachCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await guest.AttachAsync(stream, () => Task.FromResult<string?>(null), null, attachCts.Token);
        stream.BlockWrites = true;

        var pendingSend = guest.SendChat("hola");
        await Task.Delay(50);

        var watch = Stopwatch.StartNew();
        await guest.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3),
            $"DisposeAsync tardó {watch.Elapsed}.");
        Assert.True(stream.Disposed);
        try { await pendingSend.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
    }

    [Fact]
    public async Task ReliableUdp_Immediate_Close_Delivers_All_Bytes()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var received = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var listener = new UdpP2pListener(0, async (stream, _) =>
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            try
            {
                while (true)
                {
                    var read = await stream.ReadAsync(chunk.AsMemory(), cts.Token);
                    if (read <= 0) break;
                    buffer.Write(chunk, 0, read);
                }
            }
            catch { }
            received.TrySetResult(buffer.ToArray());
        }, discoverPublic: false);
        await listener.StartAsync(cts.Token);

        var client = await ReliableUdpStream.ConnectAsync(
            new[] { new IPEndPoint(IPAddress.Loopback, listener.LocalPort) }, cts.Token);
        var data = RandomNumberGenerator.GetBytes(50_000);
        await client.WriteAsync(data.AsMemory(), cts.Token);
        client.Dispose();

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
        Assert.Equal(data, got);
    }

    [Fact]
    public async Task ReliableUdp_Ignores_Wrong_Endpoint_And_Waits_For_Gap_Before_Fin()
    {
        var remote = new IPEndPoint(IPAddress.Loopback, 41000);
        var other = new IPEndPoint(IPAddress.Loopback, 41001);
        var stream = ReliableUdpStream.CreateServer(42, remote, (_, _) => { }, null);
        try
        {
            stream.OnDatagram(UdpPacket(42, ReliableUdpStream.FlagFin, 2, 0), other);
            stream.OnDatagram(UdpPacket(42, ReliableUdpStream.FlagFin, 2, 0), remote);

            var buffer = new byte[16];
            var readTask = stream.ReadAsync(buffer.AsMemory()).AsTask();
            await Task.Delay(100);
            Assert.False(readTask.IsCompleted);

            stream.OnDatagram(UdpPacket(42, 0, 1, 0, "malo"u8.ToArray()), other);
            await Task.Delay(50);
            Assert.False(readTask.IsCompleted);

            var payload = "hola"u8.ToArray();
            stream.OnDatagram(UdpPacket(42, 0, 1, 0, payload), remote);
            var count = await readTask.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(payload, buffer.AsSpan(0, count).ToArray());

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var end = await stream.ReadAsync(new byte[1].AsMemory(), cts.Token);
            Assert.Equal(0, end);
        }
        finally
        {
            stream.Dispose();
        }
    }

    [Fact]
    public async Task UdpP2pListener_Enforces_Maximum_Syn_Sessions()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var listener = new UdpP2pListener(0, async (_, _) =>
        {
            try { await gate.Task.WaitAsync(cts.Token); } catch { }
        }, discoverPublic: false, maxSessions: 4);
        await listener.StartAsync(cts.Token);

        using var attacker = new UdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, listener.LocalPort);
        for (uint i = 1; i <= 12; i++)
            await attacker.SendAsync(UdpPacket(i, ReliableUdpStream.FlagSyn, 0, 0), target);

        await Task.Delay(250);
        Assert.Equal(4, listener.ActiveSessions);
        gate.TrySetResult(true);
    }

    [Fact]
    public async Task RemoteHost_Elevate_Requires_Elevate_Permission_Not_LockAccount()
    {
        var cfg = ConfigStore.Config;
        var port = FreeTcpPort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.TrustedIds, cfg.TwoFactorEnabled, cfg.DefaultPermissions);
        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.TrustedIds = "";
            cfg.TwoFactorEnabled = false;
            // Antes la elevación se gobernaba con LockAccount: esta prueba fija la separación.
            cfg.DefaultPermissions = new Permissions { RemoteShell = true, LockAccount = true, Elevate = false };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var result = NewSignal<SystemActionResult>();
            guest.SystemActionResultReceived += r => result.TrySetResult(r);
            await guest.SendSystemAction("elevate");
            var r = await result.Task.WaitAsync(TimeSpan.FromSeconds(5), cts.Token);
            Assert.False(r.Ok);
            Assert.Contains("Permiso no concedido", r.Message);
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
            cfg.TwoFactorEnabled = saved.TwoFactorEnabled;
            cfg.DefaultPermissions = saved.DefaultPermissions;
        }
    }

    [Fact]
    public async Task RemoteHost_Rejects_Second_Concurrent_Session()
    {
        var cfg = ConfigStore.Config;
        var port = FreeTcpPort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.TrustedIds, cfg.TwoFactorEnabled, cfg.DefaultPermissions);
        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.TrustedIds = "";
            cfg.TwoFactorEnabled = false;
            cfg.DefaultPermissions = new Permissions();
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            await using var first = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);
            await WaitUntilAsync(() => host.ActiveSession is not null, TimeSpan.FromSeconds(5));
            var active = host.ActiveSession;
            Assert.NotNull(active);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RemoteGuest.ConnectDirectAsync("127.0.0.1", port, SecureTransport.LocalFingerprint,
                    () => Task.FromResult<string?>("test1234"), null, cts.Token));
            Assert.Contains("sesión activa", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Same(active, host.ActiveSession);

            var chat = NewSignal<string>();
            host.ChatReceived += text => chat.TrySetResult(text);
            await first.SendChat("sigo");
            Assert.Equal("sigo", await chat.Task.WaitAsync(TimeSpan.FromSeconds(5), cts.Token));

            await first.Bye();
            await WaitUntilAsync(() => host.ActiveSession is null, TimeSpan.FromSeconds(5));

            await using var third = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);
            Assert.Equal(cfg.Id, third.HostId);
            await third.Bye();
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.TrustedIds = saved.TrustedIds;
            cfg.TwoFactorEnabled = saved.TwoFactorEnabled;
            cfg.DefaultPermissions = saved.DefaultPermissions;
        }
    }

    [Fact]
    public async Task FileTransfer_Denied_By_Host_Is_Cancelled_Without_Done()
    {
        var cfg = ConfigStore.Config;
        var port = FreeTcpPort();
        var downloadDir = Path.Combine(Path.GetTempPath(), "midesk-deny-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDir);
        var source = Path.Combine(Path.GetTempPath(), $"midesk-deny-src-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(source, "contenido");
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.DownloadDirectory, cfg.DefaultPermissions);
        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DownloadDirectory = downloadDir;
            cfg.DefaultPermissions = new Permissions { FileManager = false };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var progress = new List<FileProgressInfo>();
            guest.FileProgress += info => { lock (progress) progress.Add(info); };
            await guest.SendFile(source).WaitAsync(TimeSpan.FromSeconds(10), cts.Token);
            await Task.Delay(100);

            lock (progress)
            {
                Assert.DoesNotContain(progress, item => !item.Incoming && item.Done);
                Assert.Contains(progress, item => !item.Incoming && item.Cancelled);
            }
            Assert.Empty(Directory.GetFiles(downloadDir));
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DownloadDirectory = saved.DownloadDirectory;
            cfg.DefaultPermissions = saved.DefaultPermissions;
            try { File.Delete(source); } catch { }
            try { Directory.Delete(downloadDir, true); } catch { }
        }
    }

    [Fact]
    public async Task FileGet_Error_Does_Not_Mark_Done_And_Keeps_Session_Alive()
    {
        var cfg = ConfigStore.Config;
        var port = FreeTcpPort();
        var downloadDir = Path.Combine(Path.GetTempPath(), "midesk-fget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDir);
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.DownloadDirectory, cfg.DefaultPermissions);
        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DownloadDirectory = downloadDir;
            cfg.DefaultPermissions = new Permissions { FileManager = true, Screen = false };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            var hostChat = NewSignal<string>();
            host.ChatReceived += text => hostChat.TrySetResult(text);
            host.Start();
            await Task.Delay(300);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = 0;
            var done = 0;
            guest.FileReceived += _ => Interlocked.Increment(ref received);
            guest.FileProgress += info => { if (info.Done) Interlocked.Increment(ref done); };
            await guest.SendFileRequest(Path.Combine(downloadDir, "no-existe.txt"));
            await Task.Delay(400);
            Assert.Equal(0, received);
            Assert.Equal(0, done);
            Assert.Empty(Directory.GetFiles(downloadDir));

            await guest.SendChat("sigue activo");
            Assert.Equal("sigue activo",
                await hostChat.Task.WaitAsync(TimeSpan.FromSeconds(5), cts.Token));
        }
        finally
        {
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DownloadDirectory = saved.DownloadDirectory;
            cfg.DefaultPermissions = saved.DefaultPermissions;
            try { Directory.Delete(downloadDir, true); } catch { }
        }
    }

    [Fact]
    public async Task ReverseTunnel_Recovers_After_Failure_And_Supports_Sequential_Connections()
    {
        var cfg = ConfigStore.Config;
        var port = FreeTcpPort();
        var listenBad = FreeTcpPort();
        var listenGood = FreeTcpPort();
        var closedPort = FreeTcpPort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.DefaultPermissions);

        var echo = new TcpListener(IPAddress.Loopback, 0);
        echo.Start();
        var echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;
        using var echoCts = new CancellationTokenSource();
        var echoTask = Task.Run(async () =>
        {
            try
            {
                while (!echoCts.IsCancellationRequested)
                {
                    var client = await echo.AcceptTcpClientAsync(echoCts.Token);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            using (client)
                            {
                                var buffer = new byte[4096];
                                int read;
                                while ((read = await client.GetStream().ReadAsync(buffer)) > 0)
                                    await client.GetStream().WriteAsync(buffer.AsMemory(0, read));
                            }
                        }
                        catch { }
                    });
                }
            }
            catch { }
        });

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DefaultPermissions = new Permissions { TcpTunnel = true };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            await using (var bad = new ReverseTunnelSession(guest, listenBad, "127.0.0.1", closedPort))
            {
                bad.Start();
                await Task.Delay(400, cts.Token);
                using var local = new TcpClient();
                await local.ConnectAsync(IPAddress.Loopback, listenBad, cts.Token);
                var buffer = new byte[1];
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                readCts.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var read = await local.GetStream().ReadAsync(buffer, readCts.Token);
                    Assert.Equal(0, read);
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (OperationCanceledException) { throw new TimeoutException("El host no cerró el túnel fallido."); }
            }
            await Task.Delay(200, cts.Token);

            await using var good = new ReverseTunnelSession(guest, listenGood, "127.0.0.1", echoPort);
            good.Start();
            await Task.Delay(400, cts.Token);
            for (var i = 0; i < 2; i++)
            {
                using var local = new TcpClient();
                await local.ConnectAsync(IPAddress.Loopback, listenGood, cts.Token);
                var payload = Encoding.UTF8.GetBytes($"inverso-{i}");
                await local.GetStream().WriteAsync(payload, cts.Token);
                var response = new byte[payload.Length];
                await local.GetStream().ReadExactlyAsync(response, cts.Token);
                Assert.Equal(payload, response);
                await Task.Delay(100, cts.Token);
            }
        }
        finally
        {
            echoCts.Cancel();
            echo.Stop();
            try { await echoTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DefaultPermissions = saved.DefaultPermissions;
        }
    }

    [Fact]
    public async Task TunnelSession_And_SocksProxy_Stress_Leave_No_WriteLocks()
    {
        var cfg = ConfigStore.Config;
        var port = FreeTcpPort();
        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode, cfg.PasswordHash,
            cfg.PasswordSalt, cfg.DefaultPermissions);
        var echo = new TcpListener(IPAddress.Loopback, 0);
        echo.Start();
        var echoPort = ((IPEndPoint)echo.LocalEndpoint).Port;
        using var echoCts = new CancellationTokenSource();
        var echoTask = Task.Run(async () =>
        {
            try
            {
                while (!echoCts.IsCancellationRequested)
                {
                    var client = await echo.AcceptTcpClientAsync(echoCts.Token);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            using (client)
                            {
                                var buffer = new byte[4096];
                                int read;
                                while ((read = await client.GetStream().ReadAsync(buffer)) > 0)
                                    await client.GetStream().WriteAsync(buffer.AsMemory(0, read));
                            }
                        }
                        catch { }
                    });
                }
            }
            catch { }
        });

        var unobserved = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, args) =>
        {
            args.SetObserved();
            Interlocked.Increment(ref unobserved);
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DefaultPermissions = new Permissions { TcpTunnel = true };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            await using var tunnel = new TunnelSession(guest, 0, "127.0.0.1", echoPort);
            tunnel.Start();
            var tunnelTasks = Enumerable.Range(0, 10).Select(async i =>
            {
                using var local = new TcpClient();
                await local.ConnectAsync(IPAddress.Loopback, tunnel.BoundPort, cts.Token);
                var payload = Encoding.UTF8.GetBytes($"tunel-{i}");
                await local.GetStream().WriteAsync(payload, cts.Token);
                var response = new byte[payload.Length];
                await local.GetStream().ReadExactlyAsync(response, cts.Token);
                Assert.Equal(payload, response);
            }).ToArray();
            await Task.WhenAll(tunnelTasks);
            await WaitUntilAsync(() => tunnel.ActiveConnections == 0, TimeSpan.FromSeconds(5));
            var tunnelLocks = LocksOf(tunnel, "_writeLocks");
            await WaitUntilAsync(() => tunnelLocks.IsEmpty, TimeSpan.FromSeconds(5));
            Assert.True(tunnelLocks.IsEmpty);

            await using var socks = new SocksProxy(guest, 0);
            socks.Start();
            var socksTasks = Enumerable.Range(0, 6).Select(async i =>
            {
                var echoed = await SocksEchoAsync(socks.BoundPort, echoPort, $"socks-{i}", cts.Token);
                Assert.Equal($"socks-{i}", echoed);
            }).ToArray();
            await Task.WhenAll(socksTasks);
            await WaitUntilAsync(() => socks.ActiveConnections == 0, TimeSpan.FromSeconds(5));
            var socksLocks = LocksOf(socks, "_writeLocks");
            await WaitUntilAsync(() => socksLocks.IsEmpty, TimeSpan.FromSeconds(5));
            Assert.True(socksLocks.IsEmpty);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Equal(0, unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
            echoCts.Cancel();
            echo.Stop();
            try { await echoTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            cfg.ListenPort = saved.ListenPort;
            cfg.Unattended = saved.Unattended;
            cfg.AccessMode = saved.AccessMode;
            cfg.PasswordHash = saved.PasswordHash;
            cfg.PasswordSalt = saved.PasswordSalt;
            cfg.DefaultPermissions = saved.DefaultPermissions;
        }
    }

    [Fact]
    public async Task StunClient_LocalIp_Is_Not_Unspecified_And_NatRanges()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var serverPort = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        var replyTask = Task.Run(async () =>
        {
            var request = await server.ReceiveAsync(cts.Token);
            var transaction = request.Buffer.AsSpan(8, 12).ToArray();
            var data = new byte[32];
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0, 2), 0x0101);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2, 2), 12);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), 0x2112A442);
            transaction.CopyTo(data, 8);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(20, 2), 0x0020);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(22, 2), 8);
            data[24] = 0;
            data[25] = 1;
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(26, 2),
                (ushort)(54321 ^ (0x2112A442 >> 16)));
            var ip = IPAddress.Parse("203.0.113.5").GetAddressBytes();
            ip[0] ^= 0x21;
            ip[1] ^= 0x12;
            ip[2] ^= 0xA4;
            ip[3] ^= 0x42;
            ip.CopyTo(data, 28);
            await server.SendAsync(data, request.RemoteEndPoint, cts.Token);
        });

        var result = await StunClient.QueryAsync("127.0.0.1", serverPort, cts.Token);
        Assert.NotNull(result);
        var stun = result!;
        Assert.Equal("203.0.113.5", stun.PublicIp);
        Assert.Equal(54321, stun.PublicPort);
        Assert.NotEqual("0.0.0.0", stun.LocalIp);
        Assert.False(string.IsNullOrWhiteSpace(stun.LocalIp));
        await replyTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(NatTypeDetector.IsPrivate("127.0.0.1"));
        Assert.True(NatTypeDetector.IsPrivate("169.254.1.2"));
        Assert.True(NatTypeDetector.IsPrivate("0.0.0.0"));
        Assert.False(NatTypeDetector.IsPrivate("8.8.8.8"));
    }

    private static byte[] UdpPacket(uint connId, byte flags, uint seq, uint ack, byte[]? payload = null)
    {
        var packet = new byte[18 + (payload?.Length ?? 0)];
        packet[0] = (byte)'M';
        packet[1] = (byte)'D';
        packet[2] = (byte)'U';
        packet[3] = (byte)'D';
        packet[4] = 1;
        packet[5] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(6, 4), connId);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(10, 4), seq);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(14, 4), ack);
        payload?.CopyTo(packet, 18);
        return packet;
    }

    private static async Task<string> ReadLineAsync(Stream stream, int maxLength)
    {
        var builder = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one);
            if (read == 0) throw new EndOfStreamException();
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') builder.Append((char)one[0]);
            if (builder.Length > maxLength) throw new InvalidDataException("línea demasiado larga");
        }
        return builder.ToString();
    }

    private static async Task<string> SocksEchoAsync(int proxyPort, int targetPort, string message,
        CancellationToken ct)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, proxyPort, ct);
        var stream = tcp.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 0 }, ct);
        var greeting = new byte[2];
        await stream.ReadExactlyAsync(greeting, ct);
        Assert.Equal(new byte[] { 5, 0 }, greeting);

        var request = new byte[10];
        request[0] = 5;
        request[1] = 1;
        request[2] = 0;
        request[3] = 1;
        request[4] = 127;
        request[5] = 0;
        request[6] = 0;
        request[7] = 1;
        request[8] = (byte)(targetPort >> 8);
        request[9] = (byte)(targetPort & 0xFF);
        await stream.WriteAsync(request, ct);
        var reply = new byte[10];
        await stream.ReadExactlyAsync(reply, ct);
        Assert.Equal(0, reply[1]);

        var data = Encoding.UTF8.GetBytes(message);
        await stream.WriteAsync(data, ct);
        var echoed = new byte[data.Length];
        await stream.ReadExactlyAsync(echoed, ct);
        return Encoding.UTF8.GetString(echoed);
    }

    private static ConcurrentDictionary<string, SemaphoreSlim> LocksOf(object target, string fieldName)
    {
        var field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return (ConcurrentDictionary<string, SemaphoreSlim>)field!.GetValue(target)!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.True(condition());
    }

    private static TaskCompletionSource<T> NewSignal<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int FreeUdpPort()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }

    private sealed class TrackingStream : Stream
    {
        private readonly MemoryStream _inner = new();
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class HandshakeBlockingStream : Stream
    {
        private readonly MemoryStream _incoming;
        private readonly TaskCompletionSource<bool> _never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HandshakeBlockingStream(byte[] incoming) => _incoming = new MemoryStream(incoming);

        public bool BlockWrites { get; set; }
        public bool Disposed { get; private set; }

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            _incoming.Read(buffer, offset, count);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_incoming.Position < _incoming.Length)
                return await _incoming.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (BlockWrites) return new ValueTask(_never.Task);
            return ValueTask.CompletedTask;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (BlockWrites) throw new IOException("escritura bloqueada");
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            if (disposing)
            {
                _never.TrySetException(new ObjectDisposedException(nameof(HandshakeBlockingStream)));
                _incoming.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
