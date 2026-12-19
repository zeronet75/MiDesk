// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class AuditCoreTests
{
    [Fact]
    public async Task ConfigStore_AddChatMessage_Is_Concurrency_Safe()
    {
        var path = ConfigStore.ChatHistoryPath;
        var directory = Path.GetDirectoryName(path)!;
        var hadFile = File.Exists(path);
        var backup = hadFile ? await File.ReadAllBytesAsync(path) : null;
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(path)) File.Delete(path);

            var tasks = Enumerable.Range(0, 100)
                .Select(i => Task.Run(() => ConfigStore.AddChatMessage("audit-peer", "out", $"msg-{i}")))
                .ToArray();
            await Task.WhenAll(tasks);

            var history = ConfigStore.LoadChatHistory()
                .Where(item => item.PeerId == "audit-peer")
                .Select(item => item.Text)
                .ToList();
            Assert.Equal(100, history.Count);
            Assert.Equal(100, history.Distinct().Count());
            for (var i = 0; i < 100; i++)
                Assert.Contains($"msg-{i}", history);
        }
        finally
        {
            Directory.CreateDirectory(directory);
            if (hadFile && backup is not null)
                await File.WriteAllBytesAsync(path, backup);
            else
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }

    [Fact]
    public void ConfigStore_ClearChatHistory_Only_Removes_Requested_Peer()
    {
        var path = ConfigStore.ChatHistoryPath;
        var directory = Path.GetDirectoryName(path)!;
        var hadFile = File.Exists(path);
        var backup = hadFile ? File.ReadAllBytes(path) : null;
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(path)) File.Delete(path);

            ConfigStore.AddChatMessage("peer-a", "out", "hola a");
            ConfigStore.AddChatMessage("peer-b", "out", "hola b");
            ConfigStore.ClearChatHistory("peer-a");

            var history = ConfigStore.LoadChatHistory();
            Assert.DoesNotContain(history, item => item.PeerId == "peer-a");
            Assert.Contains(history, item => item.PeerId == "peer-b");
        }
        finally
        {
            Directory.CreateDirectory(directory);
            if (hadFile && backup is not null) File.WriteAllBytes(path, backup);
            else
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }

    [Fact]
    public void ConfigStore_Caps_Chat_History_Per_Peer()
    {
        var path = ConfigStore.ChatHistoryPath;
        var directory = Path.GetDirectoryName(path)!;
        var hadFile = File.Exists(path);
        var backup = hadFile ? File.ReadAllBytes(path) : null;
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(path)) File.Delete(path);

            for (var i = 0; i < ConfigStore.MaxChatMessagesPerPeer + 5; i++)
                ConfigStore.AddChatMessage("peer-cap", "out", $"m{i}");

            var mine = ConfigStore.LoadChatHistory().Where(x => x.PeerId == "peer-cap").ToList();
            Assert.Equal(ConfigStore.MaxChatMessagesPerPeer, mine.Count);
            Assert.Equal("m5", mine[0].Text); // se descartan los más antiguos
        }
        finally
        {
            Directory.CreateDirectory(directory);
            if (hadFile && backup is not null) File.WriteAllBytes(path, backup);
            else
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }

    [Fact]
    public void Permissions_Elevate_Is_Independent_From_LockAccount()
    {
        var perms = new Permissions { LockAccount = true };
        Assert.False(perms.Elevate);

        perms.Set(nameof(Permissions.Elevate), true);
        Assert.True(perms.Get(nameof(Permissions.Elevate)));

        Assert.Contains(Permissions.All, item => item.Key == nameof(Permissions.Elevate));
        Assert.Contains(Permissions.All,
            item => item.Key == nameof(Permissions.LockAccount) &&
                    item.Label == "Autorizado para bloquear el puesto al finalizar");
    }

    [Fact]
    public void ConfigStore_Writes_Atomically_And_Backs_Up_Corrupt_Config()
    {
        var dir = Path.Combine(Path.GetTempPath(), "midesk-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var dataPath = Path.Combine(dir, "contacts.json");
            ConfigStore.WriteAllTextAtomic(dataPath, "contenido");
            Assert.Equal("contenido", File.ReadAllText(dataPath));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp-*"));

            var configPath = Path.Combine(dir, "config.json");
            const string corrupt = "{ esto no es json";
            File.WriteAllText(configPath, corrupt);
            var loaded = ConfigStore.LoadConfigFromFile(configPath);
            Assert.NotNull(loaded);
            Assert.True(File.Exists(configPath + ".bad"));
            Assert.Equal(corrupt, File.ReadAllText(configPath + ".bad"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task FileNames_CreateUnique_Is_Exclusive_And_Rejects_Traversal()
    {
        var dir = Path.Combine(Path.GetTempPath(), "midesk-names-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var invalid in new string?[] { null, "", "   ", ".", "..", "sub/file.txt", "..\\evil.txt" })
            {
                var value = invalid;
                Assert.Throws<ArgumentException>(() => FileNames.CreateUnique(dir, value));
            }

            var existing = Path.Combine(dir, "informe.pdf");
            await File.WriteAllTextAsync(existing, "uno");

            var (firstPath, firstStream) = FileNames.CreateUnique(dir, "informe.pdf");
            using (firstStream)
                await firstStream.WriteAsync(Encoding.UTF8.GetBytes("dos"));
            Assert.NotEqual(existing, firstPath);
            Assert.Equal("uno", await File.ReadAllTextAsync(existing));
            Assert.Equal("dos", await File.ReadAllTextAsync(firstPath));

            var paths = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(() =>
            {
                var (createdPath, stream) = FileNames.CreateUnique(dir, "concurrente.bin");
                using (stream)
                {
                    var bytes = Encoding.UTF8.GetBytes(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    stream.Write(bytes, 0, bytes.Length);
                }
                return createdPath;
            })));

            Assert.Equal(32, paths.Distinct().Count());
            Assert.All(paths, p => Assert.True(File.Exists(p)));
            Assert.Equal("uno", await File.ReadAllTextAsync(existing));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task NetUtil_ReadLine_Rejects_Overlong_And_Allows_Configured_Limit()
    {
        var tooLong = new MemoryStream(Encoding.UTF8.GetBytes(new string('a', 5000) + "\n"));
        await Assert.ThrowsAsync<InvalidDataException>(() => NetUtil.ReadLineAsync(tooLong));

        var payload = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        using var ms = new MemoryStream();
        ms.Write(Encoding.UTF8.GetBytes(new string('b', 6000) + "\n"));
        ms.Write(payload);
        ms.Position = 0;

        var line = await NetUtil.ReadLineAsync(ms, maxLength: 7000);
        Assert.Equal(6000, line.Length);
        var remaining = new byte[payload.Length];
        await ms.ReadExactlyAsync(remaining);
        Assert.Equal(payload, remaining);
    }

    [Fact]
    public async Task Protocol_Receive_Rejects_MaxBinary_Before_Allocating()
    {
        var header = new byte[8];
        BitConverter.TryWriteBytes(header.AsSpan(0, 4), 2);
        BitConverter.TryWriteBytes(header.AsSpan(4, 4), 64_000_000);
        using var ms = new MemoryStream(header);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Protocol.ReceiveAsync(ms, maxJson: 1024, maxBinary: 1024));
        Assert.Equal(8, ms.Position);
    }

    [Fact]
    public void Identity_Only_Accepts_Ascii_Digits()
    {
        Assert.Equal("", IdentityService.NormalizeId("\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668\u0669"));
        Assert.Equal("", IdentityService.NormalizeId("\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16\uFF17\uFF18\uFF19"));
        Assert.False(IdentityService.IsValidId("\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668\u0669"));
        Assert.Equal("123456789", IdentityService.NormalizeId("123 456 789"));
    }

    [Fact]
    public void Totp_Replay_Prevention_Is_Opt_In_And_Rejects_Reuse()
    {
        var secret = TotpService.NewSecret();
        var now = DateTime.UtcNow;
        var code = TotpService.Compute(secret, now);

        Assert.True(TotpService.Verify(secret, code, now));
        Assert.True(TotpService.Verify(secret, code, now));
        Assert.True(TotpService.Verify(secret, code, now, preventReplay: true));
        Assert.False(TotpService.Verify(secret, code, now, preventReplay: true));
    }

    [Fact]
    public async Task RelayPool_Clients_Is_An_Immutable_Snapshot()
    {
        var config = new AppConfig
        {
            RelayHost = "",
            RelayPort = 0,
            ExtraRelays = ""
        };
        await using var pool = new RelayPool(config, (_, _) => Task.CompletedTask);
        var snapshot = pool.Clients;
        Assert.Single(snapshot);

        config.ExtraRelays = "127.0.0.1";
        await pool.ReloadAsync();
        Assert.Equal(2, pool.Clients.Count);
        Assert.Single(snapshot);
    }
}
