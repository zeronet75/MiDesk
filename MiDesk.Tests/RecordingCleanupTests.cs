// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using MiDesk.Services;

namespace MiDesk.Tests;
public sealed class RecordingCleanupTests
{
    [Fact]
    public void Run_Deletes_Only_Old_Recordings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "midesk-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var old = Path.Combine(dir, "midesk_sesion_20261101_101010_123_abcdef12.mp4");
            var recent = Path.Combine(dir, "midesk_sesion_20261220_101010_123_abcdef12.mp4");
            var foreign = Path.Combine(dir, "vieja.mp4");
            var other = Path.Combine(dir, "nota.txt");
            File.WriteAllText(old, "x");
            File.WriteAllText(recent, "x");
            File.WriteAllText(foreign, "x");
            File.WriteAllText(other, "x");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-40));
            File.SetLastWriteTime(foreign, DateTime.Now.AddDays(-40));

            var removed = RecordingCleanup.Run(dir, 30);

            Assert.Equal(1, removed);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            // Un .mp4 ajeno a MiDesk nunca se borra, aunque sea antiguo.
            Assert.True(File.Exists(foreign));
            Assert.True(File.Exists(other));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Run_With_Zero_Days_Does_Nothing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "midesk-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var old = Path.Combine(dir, "vieja.mp4");
            File.WriteAllText(old, "x");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-400));
            Assert.Equal(0, RecordingCleanup.Run(dir, 0));
            Assert.True(File.Exists(old));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Saved_Permissions_RoundTrip()
    {
        var path = ConfigStore.PermissionsPath;
        var backup = path + ".test-bak";
        Directory.CreateDirectory(ConfigStore.DataDir);
        if (File.Exists(path)) File.Move(path, backup, overwrite: true);
        try
        {
            ConfigStore.SavePermissionsFor("111111111", new Permissions { Screen = true, Control = false, Sound = true });
            var loaded = ConfigStore.LoadPermissionsFor("111111111");
            Assert.NotNull(loaded);
            Assert.True(loaded!.Screen);
            Assert.False(loaded.Control);
            Assert.True(loaded.Sound);

            ConfigStore.ForgetPermissionsFor("111111111");
            Assert.Null(ConfigStore.LoadPermissionsFor("111111111"));
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            if (File.Exists(backup)) File.Move(backup, path, overwrite: true);
        }
    }

    [Fact]
    public void Qr_Code_Is_Generated_For_An_Id()
    {
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode("823412080", QRCoder.QRCodeGenerator.ECCLevel.Q);
        var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
        Assert.True(png.Length > 100);
        Assert.Equal(0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
    }

    [Fact]
    public void TransferHistory_Add_Load_And_Clear()
    {
        var path = TransferHistory.PathFile;
        var backup = path + ".test-bak";
        Directory.CreateDirectory(ConfigStore.DataDir);
        if (File.Exists(path)) File.Move(path, backup, overwrite: true);
        var file = Path.Combine(Path.GetTempPath(), "midesk-transfer-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(file, "12345");
            TransferHistory.Clear();
            TransferHistory.Add("out", "111111111", file);
            TransferHistory.Add("in", "222222222", file);

            var entries = TransferHistory.Load();
            Assert.Equal(2, entries.Count);
            Assert.Equal("Enviado", entries[0].DirectionText);
            Assert.Equal("Recibido", entries[1].DirectionText);
            Assert.Equal(5, entries[0].Size);

            TransferHistory.Clear();
            Assert.Empty(TransferHistory.Load());
        }
        finally
        {
            try { File.Delete(file); } catch { }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            if (File.Exists(backup)) File.Move(backup, path, overwrite: true);
        }
    }

    [Fact]
    public void ConnectionLog_Add_Load_And_Clear()
    {
        var path = ConnectionLog.PathFile;
        var backup = path + ".test-bak";
        Directory.CreateDirectory(ConfigStore.DataDir);
        if (File.Exists(path)) File.Move(path, backup, overwrite: true);
        try
        {
            ConnectionLog.Clear();
            ConnectionLog.Add("in", "111111111", "Equipo A", "LAN");
            ConnectionLog.Add("out", "222222222", "Equipo B", "Relay");
            var entries = ConnectionLog.Load();
            Assert.Equal(2, entries.Count);
            Assert.Equal("Entrante", entries[0].DirectionText);
            Assert.Equal("Saliente", entries[1].DirectionText);
            Assert.Equal("Equipo B", entries[1].Name);

            ConnectionLog.Clear();
            Assert.Empty(ConnectionLog.Load());
        }
        finally
        {
            try { ConnectionLog.Clear(); } catch { }
            if (File.Exists(backup)) File.Move(backup, path, overwrite: true);
        }
    }
}
