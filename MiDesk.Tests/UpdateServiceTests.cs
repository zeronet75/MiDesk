// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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
