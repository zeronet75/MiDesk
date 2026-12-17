// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class ManualServiceTests
{
    [Theory]
    [InlineData("manual:conectar", "conectar")]
    [InlineData("MANUAL:Sesion", "sesion")]
    [InlineData(" manual:tunel ", "tunel")]
    public void SectionFromUrl_Reads_Manual_Links(string url, string expected)
    {
        Assert.Equal(expected, ManualService.SectionFromUrl(url));
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("manual:")]
    [InlineData("manual:../secreto")]
    [InlineData("manual:con espacio")]
    [InlineData("")]
    [InlineData(null)]
    public void SectionFromUrl_Rejects_Other_Links(string? url)
    {
        Assert.Null(ManualService.SectionFromUrl(url));
    }

    [Fact]
    public void Extract_Writes_The_Embedded_Manual()
    {
        var path = ManualService.Extract();
        Assert.True(File.Exists(path));
        var html = File.ReadAllText(path);
        Assert.Contains("Manual de MiDesk", html);
        Assert.Contains("id=\"conectar\"", html);
        Assert.Contains("id=\"recientes\"", html);
    }

    [Fact]
    public void News_Parse_Keeps_Manual_Links()
    {
        var json = "[{\"title\":\"Conecta\",\"text\":\"...\",\"url\":\"manual:conectar\"}," +
                   "{\"title\":\"Web\",\"text\":\"...\",\"url\":\"https://example.com\"}," +
                   "{\"title\":\"Mal\",\"text\":\"...\",\"url\":\"javascript:alert(1)\"}]";
        var items = NewsService.Parse(json);
        Assert.Equal(3, items.Count);
        Assert.Equal("manual:conectar", items[0].Url);
        Assert.Equal("https://example.com", items[1].Url);
        Assert.Equal("", items[2].Url);
    }
}
