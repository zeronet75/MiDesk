// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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
