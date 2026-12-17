// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class ThemeTests
{
    [Theory]
    [InlineData("oscuro", false, "Themes/Dark.xaml")]
    [InlineData("claro", false, "Themes/Light.xaml")]
    [InlineData("claro", true, "Themes/Light.xaml")]
    [InlineData("sistema", true, "Themes/Light.xaml")]
    [InlineData("sistema", false, "Themes/Dark.xaml")]
    [InlineData(null, false, "Themes/Dark.xaml")]
    public void DictionaryPath_Resolves_Theme_And_System(string? theme, bool systemLight, string expected)
    {
        Assert.Equal(expected, ThemeService.DictionaryPath(theme, systemLight));
    }

    [Fact]
    public void IsLight_Only_For_Claro_Or_Light_System()
    {
        Assert.True(ThemeService.IsLight("claro", false));
        Assert.True(ThemeService.IsLight("sistema", true));
        Assert.False(ThemeService.IsLight("sistema", false));
        Assert.False(ThemeService.IsLight("oscuro", true));
    }
}
