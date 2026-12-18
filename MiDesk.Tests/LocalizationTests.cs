// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void Translates_Exact_And_Prefixed_Strings()
    {
        LocalizationService.SetLanguage("en");
        try
        {
            Assert.Equal("Record screen", LocalizationService.T("Grabar pantalla"));
            Assert.Equal("⏺  Record screen", LocalizationService.T("⏺  Grabar pantalla"));
            Assert.Equal("Quality: 80 %", LocalizationService.T("Calidad: 80 %"));
            Assert.Equal("File received: C:\\x.txt", LocalizationService.T("Archivo recibido: C:\\x.txt"));
        }
        finally
        {
            LocalizationService.SetLanguage("es");
        }
    }

    [Fact]
    public void Keeps_Unknown_And_Spanish_Text()
    {
        LocalizationService.SetLanguage("en");
        try
        {
            Assert.Equal("Texto desconocido", LocalizationService.T("Texto desconocido"));
            Assert.Equal("MiDesk 0.1", LocalizationService.T("MiDesk 0.1"));
        }
        finally
        {
            LocalizationService.SetLanguage("es");
        }

        Assert.Equal("Configuración", LocalizationService.T("Configuración"));
        Assert.Equal("Configuración", LocalizationService.T("Settings"));
        Assert.Equal("Oscuro", LocalizationService.T("Dark"));
    }

    [Fact]
    public void Translates_Xaml_Literals()
    {
        LocalizationService.SetLanguage("en");
        try
        {
            Assert.Equal("Cards", LocalizationService.T("Tarjetas"));
            Assert.Equal("Compact list", LocalizationService.T("Lista compacta"));
            Assert.Equal("📘  User manual", LocalizationService.T("📘  Manual de uso"));
            Assert.Equal("Transfer history", LocalizationService.T("Historial de transferencias"));
            Assert.Equal("Resend", LocalizationService.T("Reenviar"));
            Assert.Equal("No transfers recorded.", LocalizationService.T("Sin transferencias registradas."));
        }
        finally
        {
            LocalizationService.SetLanguage("es");
        }
    }

    [Fact]
    public void FromDisplay_Returns_Internal_Spanish()
    {
        LocalizationService.SetLanguage("en");
        try
        {
            Assert.Equal("Configuración", LocalizationService.FromDisplay("Settings"));
            Assert.Equal("Oscuro", LocalizationService.FromDisplay("Dark"));
            Assert.Equal("Texto libre", LocalizationService.FromDisplay("Texto libre"));
        }
        finally
        {
            LocalizationService.SetLanguage("es");
        }
    }
}
