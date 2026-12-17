// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class LogTests
{
    [Fact]
    public void Log_Rotates_When_It_Grows_Too_Much()
    {
        var path = Log.PathFile;
        var backup = path + ".test-bak";
        Directory.CreateDirectory(ConfigStore.DataDir);
        try
        {
            if (File.Exists(path)) File.Move(path, backup, overwrite: true);
            File.WriteAllText(path, new string('x', 6 * 1024 * 1024));

            Log.Write("prueba de rotacion");

            Assert.True(File.Exists(path + ".1"));
            Assert.True(new FileInfo(path).Length < 1024 * 1024);
        }
        finally
        {
            try { File.Delete(path + ".1"); } catch { }
            if (File.Exists(backup)) File.Move(backup, path, overwrite: true);
        }
    }
}
