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
            var old = Path.Combine(dir, "vieja.mp4");
            var recent = Path.Combine(dir, "nueva.mp4");
            var other = Path.Combine(dir, "nota.txt");
            File.WriteAllText(old, "x");
            File.WriteAllText(recent, "x");
            File.WriteAllText(other, "x");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-40));

            var removed = RecordingCleanup.Run(dir, 30);

            Assert.Equal(1, removed);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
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
