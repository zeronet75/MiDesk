// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("v0.2.0", "0.1.0", 1)]
    [InlineData("0.1.0", "0.1.0", 0)]
    [InlineData("v0.1.0", "0.1.0", 0)]
    [InlineData("0.1.1", "0.1.0", 1)]
    [InlineData("v0.0.9", "0.1.0", -1)]
    [InlineData("1.0", "0.9.9", 1)]
    [InlineData("v1.2.3-beta", "1.2.3", 0)]
    public void CompareVersions_Orders_Releases(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(UpdateService.CompareVersions(a, b)));
    }

    [Fact]
    public void CurrentVersion_Is_A_Version_Number()
    {
        Assert.Matches(@"^\d+\.\d+", UpdateService.CurrentVersion);
    }

    [Fact]
    public void PickRelease_Uses_Latest_Or_Newest_NonDraft()
    {
        using var doc = JsonDocument.Parse("""
        [
          {"tag_name":"v2.0.0-beta","draft":true},
          {"tag_name":"v1.5.0-beta","draft":false},
          {"tag_name":"v1.4.0","draft":false}
        ]
        """);

        var stable = UpdateService.PickRelease(doc.RootElement, beta: false);
        Assert.Equal(JsonValueKind.Array, stable.ValueKind);

        var beta = UpdateService.PickRelease(doc.RootElement, beta: true);
        Assert.Equal("v1.5.0-beta", beta.GetProperty("tag_name").GetString());
    }

    [Fact]
    public void ParseRelease_Prefers_Asset_Digest_And_Finds_Sha256_Asset()
    {
        var asset = "MiDesk-99.0.0" + UpdateService.AssetSuffix;
        var json = $$"""
        {
          "tag_name": "v99.0.0",
          "assets": [
            { "name": "{{asset}}", "browser_download_url": "https://example.com/x", "size": 123, "digest": "sha256:ABCDEF" },
            { "name": "{{asset}}.sha256", "browser_download_url": "https://example.com/x.sha256" }
          ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        var info = UpdateService.ParseRelease(doc.RootElement, beta: false);
        Assert.NotNull(info);
        Assert.Equal("ABCDEF", info.Sha256);
        Assert.Equal("https://example.com/x.sha256", info.Sha256Url);
        Assert.Equal(123, info.Size);
        Assert.Equal("99.0.0", info.Version);
    }

    [Fact]
    public void ParseRelease_Falls_Back_To_Sha256_Asset_When_Api_Has_No_Digest()
    {
        var asset = "MiDesk-99.0.0" + UpdateService.AssetSuffix;
        var json = $$"""
        {
          "tag_name": "v99.0.0",
          "assets": [
            { "name": "{{asset}}", "browser_download_url": "https://example.com/x", "size": 123 },
            { "name": "{{asset}}.sha256", "browser_download_url": "https://example.com/x.sha256" }
          ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        var info = UpdateService.ParseRelease(doc.RootElement, beta: false);
        Assert.NotNull(info);
        Assert.Equal("", info.Sha256);
        Assert.Equal("https://example.com/x.sha256", info.Sha256Url);
    }

    [Fact]
    public void ParseRelease_Ignores_Releases_Already_Installed()
    {
        var asset = "MiDesk-0.0.1" + UpdateService.AssetSuffix;
        var json = $$"""
        {
          "tag_name": "v0.0.1",
          "assets": [ { "name": "{{asset}}", "browser_download_url": "https://example.com/x" } ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        Assert.Null(UpdateService.ParseRelease(doc.RootElement, beta: false));
    }

    [Fact]
    public async Task Download_Verifies_Against_Sha256_Asset_When_Api_Has_No_Digest()
    {
        var payload = Encoding.UTF8.GetBytes("instalador de prueba " + Guid.NewGuid());
        var hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        using var server = new LocalHttpServer(new Dictionary<string, byte[]>
        {
            ["/setup.exe"] = payload,
            ["/setup.exe.sha256"] = Encoding.ASCII.GetBytes(hash + "  MiDesk-setup.exe\n")
        });
        var info = new UpdateInfo
        {
            Version = "99.0.0",
            Name = "MiDesk-99.0.0-" + Guid.NewGuid().ToString("N") + "-setup.exe",
            Url = server.Url("/setup.exe"),
            Size = payload.Length,
            Sha256Url = server.Url("/setup.exe.sha256")
        };

        var path = await UpdateService.DownloadAsync(info, null, CancellationToken.None);
        Assert.Equal(hash,
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant());
    }

    [Fact]
    public async Task Download_Rejects_Content_That_Does_Not_Match_The_Sha256_Asset()
    {
        var payload = Encoding.UTF8.GetBytes("instalador alterado " + Guid.NewGuid());
        using var server = new LocalHttpServer(new Dictionary<string, byte[]>
        {
            ["/setup.exe"] = payload,
            ["/setup.exe.sha256"] = Encoding.ASCII.GetBytes(new string('0', 64) + "  MiDesk-setup.exe\n")
        });
        var info = new UpdateInfo
        {
            Version = "99.0.0",
            Name = "MiDesk-99.0.0-" + Guid.NewGuid().ToString("N") + "-setup.exe",
            Url = server.Url("/setup.exe"),
            Size = payload.Length,
            Sha256Url = server.Url("/setup.exe.sha256")
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateService.DownloadAsync(info, null, CancellationToken.None));
    }

    [Fact]
    public async Task Download_Rejects_When_No_Sha256_Is_Published()
    {
        var payload = Encoding.UTF8.GetBytes("instalador sin firma " + Guid.NewGuid());
        using var server = new LocalHttpServer(new Dictionary<string, byte[]>
        {
            ["/setup.exe"] = payload
        });
        var info = new UpdateInfo
        {
            Version = "99.0.0",
            Name = "MiDesk-99.0.0-" + Guid.NewGuid().ToString("N") + "-setup.exe",
            Url = server.Url("/setup.exe"),
            Size = payload.Length
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateService.DownloadAsync(info, null, CancellationToken.None));
    }

    [Fact]
    public void IsPortable_Detects_The_Marker_File()
    {
        var marker = Path.Combine(AppContext.BaseDirectory, "portable.txt");
        try
        {
            Assert.False(UpdateService.IsPortable);
            Assert.Equal("-setup.exe", UpdateService.AssetSuffix);
            File.WriteAllText(marker, "test");
            Assert.True(UpdateService.IsPortable);
            Assert.Equal("-portable.zip", UpdateService.AssetSuffix);
        }
        finally
        {
            if (File.Exists(marker)) File.Delete(marker);
        }
        Assert.False(UpdateService.IsPortable);
    }
}

/// <summary>Servidor HTTP mínimo en loopback para probar descargas sin salir a la red.</summary>
internal sealed class LocalHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly Dictionary<string, byte[]> _routes;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly int _port;

    public LocalHttpServer(Dictionary<string, byte[]> routes)
    {
        _routes = routes;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    public string Url(string path) => $"http://127.0.0.1:{_port}{path}";

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync();
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
                var path = requestLine?.Split(' ') is { Length: >= 2 } parts ? parts[1] : "";
                var found = _routes.TryGetValue(path, out var body);
                var status = found ? "200 OK" : "404 Not Found";
                var payload = body ?? Array.Empty<byte>();
                var header = $"HTTP/1.1 {status}\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
                await stream.WriteAsync(payload);
                await stream.FlushAsync();
            }
            catch { }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try { _loop.Wait(TimeSpan.FromSeconds(5)); } catch { }
        _cts.Dispose();
    }
}
