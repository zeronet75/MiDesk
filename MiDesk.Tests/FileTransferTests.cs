// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class FileTransferTests
{
    [Fact]
    public async Task Guest_Downloads_File_From_Host()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "midesk-dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDirectory);

        var source = Path.Combine(Path.GetTempPath(), $"midesk-src-{Guid.NewGuid():N}.txt");
        var content = "descarga " + Guid.NewGuid();
        await File.WriteAllTextAsync(source, content);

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
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            guest.FileReceived += path => received.TrySetResult(path);

            await guest.SendFileRequest(source);
            var downloaded = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

            Assert.Equal(content, await File.ReadAllTextAsync(downloaded, cts.Token));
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
            cfg.DefaultPermissions = savedPermissions;

            try { File.Delete(source); } catch { }
            try { Directory.Delete(downloadDirectory, true); } catch { }
        }
    }

    [Fact]
    public async Task Clipboard_File_Is_Flagged_On_Host()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "midesk-clip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDirectory);

        var source = Path.Combine(Path.GetTempPath(), $"midesk-clip-src-{Guid.NewGuid():N}.txt");
        var content = "portapapeles " + Guid.NewGuid();
        await File.WriteAllTextAsync(source, content);

        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode,
            cfg.PasswordHash, cfg.PasswordSalt, cfg.DownloadDirectory);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DownloadDirectory = downloadDirectory;
            cfg.DefaultPermissions = new Permissions { FileManager = true, ClipboardFiles = true };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = new TaskCompletionSource<(string Path, bool Clipboard)>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.FilesReceived += (path, clipboard) => received.TrySetResult((path, clipboard));

            await guest.SendFile(source, clipboard: true);
            var result = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

            Assert.True(result.Clipboard);
            Assert.Equal(content, await File.ReadAllTextAsync(result.Path, cts.Token));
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
            cfg.DefaultPermissions = savedPermissions;

            try { File.Delete(source); } catch { }
            try { Directory.Delete(downloadDirectory, true); } catch { }
        }
    }

    [Fact]
    public async Task Print_File_Is_Requested_On_Host()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "midesk-print-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDirectory);
        var source = Path.Combine(Path.GetTempPath(), $"midesk-print-src-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(source, "imprimir");

        var saved = (cfg.ListenPort, cfg.Unattended, cfg.AccessMode,
            cfg.PasswordHash, cfg.PasswordSalt, cfg.DownloadDirectory, cfg.ApplyPrint);
        var savedPermissions = cfg.DefaultPermissions;

        try
        {
            cfg.ListenPort = port;
            cfg.Unattended = true;
            cfg.AccessMode = "always";
            cfg.DownloadDirectory = downloadDirectory;
            cfg.ApplyPrint = false;
            cfg.DefaultPermissions = new Permissions { FileManager = true, Print = true };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var requested = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.PrintRequested += path => requested.TrySetResult(path);

            await guest.SendFile(source, print: true);
            var printPath = await requested.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

            Assert.True(File.Exists(printPath));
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
            cfg.ApplyPrint = saved.ApplyPrint;
            cfg.DefaultPermissions = savedPermissions;

            try { File.Delete(source); } catch { }
            try { Directory.Delete(downloadDirectory, true); } catch { }
        }
    }

    [Fact]
    public async Task Download_Is_Denied_Without_Permission()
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
            cfg.DefaultPermissions = new Permissions { FileManager = false };
            IdentityService.SetPassword(cfg, "test1234");

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = 0;
            guest.FileReceived += _ => Interlocked.Increment(ref received);

            await guest.SendFileRequest(@"C:\Windows\win.ini");
            await Task.Delay(700, cts.Token);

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

    [Fact]
    public async Task Send_File_Resumes_From_Partial()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "midesk-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDirectory);
        var source = Path.Combine(Path.GetTempPath(), $"midesk-resume-src-{Guid.NewGuid():N}.bin");
        var content = new byte[300 * 1024];
        new Random(42).NextBytes(content);
        await File.WriteAllBytesAsync(source, content);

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

            // Parte previa: la primera mitad ya estaba recibida.
            var half = content.Length / 2;
            var partPath = FileNames.PartPath(downloadDirectory, Path.GetFileName(source),
                content.Length, FileNames.ResumeKey(source));
            await File.WriteAllBytesAsync(partPath, content[..half]);

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.FilesReceived += (path, _) => received.TrySetResult(path);
            var offsets = new List<long>();
            guest.FileProgress += info =>
            {
                if (!info.Incoming && !info.Done && !info.Cancelled)
                    lock (offsets) offsets.Add(info.Transferred);
            };

            await guest.SendFile(source);
            var finalPath = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

            Assert.Equal(content, await File.ReadAllBytesAsync(finalPath, cts.Token));
            Assert.False(File.Exists(partPath));
            lock (offsets) Assert.Contains(half, offsets);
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
            cfg.DefaultPermissions = savedPermissions;

            try { File.Delete(source); } catch { }
            try { Directory.Delete(downloadDirectory, true); } catch { }
        }
    }

    [Fact]
    public async Task Download_Resumes_From_Partial()
    {
        var cfg = ConfigStore.Config;
        var port = FreePort();
        var downloadDirectory = Path.Combine(Path.GetTempPath(), "midesk-dlresume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadDirectory);
        var source = Path.Combine(Path.GetTempPath(), $"midesk-dlresume-src-{Guid.NewGuid():N}.bin");
        var content = new byte[300 * 1024];
        new Random(7).NextBytes(content);
        await File.WriteAllBytesAsync(source, content);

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

            // Parte previa en el lado del invitado: la primera mitad ya recibida.
            var half = content.Length / 2;
            var partPath = FileNames.PartPath(downloadDirectory, Path.GetFileName(source),
                content.Length, FileNames.ResumeKey(source));
            await File.WriteAllBytesAsync(partPath, content[..half]);

            await using var host = new RemoteHost(cfg);
            host.Start();
            await Task.Delay(300);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var guest = await RemoteGuest.ConnectDirectAsync(
                "127.0.0.1", port, SecureTransport.LocalFingerprint,
                () => Task.FromResult<string?>("test1234"), null, cts.Token);

            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            guest.FileReceived += path => received.TrySetResult(path);
            var offsets = new List<long>();
            guest.FileProgress += info =>
            {
                if (info.Incoming && !info.Done && !info.Cancelled)
                    lock (offsets) offsets.Add(info.Transferred);
            };

            await guest.SendFileRequest(source);
            var finalPath = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

            Assert.Equal(content, await File.ReadAllBytesAsync(finalPath, cts.Token));
            Assert.False(File.Exists(partPath));
            lock (offsets) Assert.Contains(half, offsets);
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
            cfg.DefaultPermissions = savedPermissions;

            try { File.Delete(source); } catch { }
            try { Directory.Delete(downloadDirectory, true); } catch { }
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
