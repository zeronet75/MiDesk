// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class ImprovementsTests
{
    [Fact]
    public void UniquePath_DoesNotOverwriteExistingFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "midesk-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var first = FileNames.UniquePath(dir, "informe.pdf");
            Assert.Equal(Path.Combine(dir, "informe.pdf"), first);
            File.WriteAllText(first, "uno");

            var second = FileNames.UniquePath(dir, "informe.pdf");
            Assert.Equal(Path.Combine(dir, "informe (1).pdf"), second);
            File.WriteAllText(second, "dos");

            var third = FileNames.UniquePath(dir, "informe.pdf");
            Assert.Equal(Path.Combine(dir, "informe (2).pdf"), third);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void TrustedIds_NormalizesSpacesAndSeparators()
    {
        var cfg = new AppConfig { TrustedIds = "111 222 333, 444555666" };
        Assert.True(ConfigStore.IsTrustedId(cfg, "111222333"));
        Assert.True(ConfigStore.IsTrustedId(cfg, "444555666"));
        Assert.False(ConfigStore.IsTrustedId(cfg, "999888777"));
    }
}
