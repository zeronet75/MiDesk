// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class PrintBridgeTests
{
    [Theory]
    [InlineData("informe.pdf", true)]
    [InlineData("foto.JPG", true)]
    [InlineData("carta.docx", true)]
    [InlineData("programa.exe", false)]
    [InlineData("notas", false)]
    public void IsPrintable_Filtra_Por_Extension(string name, bool expected)
    {
        var path = Path.Combine(Path.GetTempPath(), "tiradas", name);
        Assert.Equal(expected, PrintBridge.IsPrintable(path));
    }

    [Fact]
    public void IsPrintable_Ignora_La_Carpeta_Enviados()
    {
        var path = Path.Combine(Path.GetTempPath(), "tiradas", PrintBridge.SentFolderName, "informe.pdf");
        Assert.False(PrintBridge.IsPrintable(path));
    }

    [Fact]
    public async Task Bridge_Envia_Lo_Que_Aparece_Y_Lo_Mueve_A_Enviados()
    {
        var folder = Path.Combine(Path.GetTempPath(), "midesk-print-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var bridge = new PrintBridge(folder, path =>
        {
            sent.TrySetResult(path);
            return Task.CompletedTask;
        });
        bridge.Start();

        var file = Path.Combine(folder, "documento.pdf");
        await File.WriteAllBytesAsync(file, "contenido de prueba"u8.ToArray());

        var completed = await sent.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(file, completed);

        // El original se mueve a «Enviados» para no repetirlo.
        var moved = Path.Combine(folder, PrintBridge.SentFolderName, "documento.pdf");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!File.Exists(moved) && DateTime.UtcNow < deadline)
            await Task.Delay(100);

        Assert.True(File.Exists(moved), "el documento debería estar en la carpeta Enviados");
        Assert.False(File.Exists(file));

        Directory.Delete(folder, recursive: true);
    }
}
