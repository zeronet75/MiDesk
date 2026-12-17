// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class VirtualPrinterServiceTests
{
    [Fact]
    public void ResolveFolder_Usa_Carpeta_Por_Defecto_Si_Esta_Vacia()
    {
        var folder = VirtualPrinterService.ResolveFolder("  ");
        Assert.Equal(Path.GetFullPath(VirtualPrinterService.DefaultFolder), folder);
        Assert.EndsWith("MiDesk Impresora Virtual", folder, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolvePort_Apunta_Al_Pdf_Fijo_Dentro_De_La_Carpeta()
    {
        var baseFolder = Path.Combine(Path.GetTempPath(), "midesk-printer-test");
        var port = VirtualPrinterService.ResolvePort(baseFolder);
        Assert.Equal(Path.Combine(Path.GetFullPath(baseFolder), VirtualPrinterService.JobFileName), port);
        Assert.EndsWith(".pdf", port, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Constantes_Impresora_Validas()
    {
        Assert.Contains("MiDesk", VirtualPrinterService.PrinterName, StringComparison.Ordinal);
        Assert.Equal("Microsoft Print To PDF", VirtualPrinterService.DriverName);
    }
}
