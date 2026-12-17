// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Sockets;
using MiDesk.Services;
using Vortice.DXGI;

namespace MiDesk.Tests;

public sealed class AuditWindowsTests
{
    [Theory]
    [InlineData(0x21, true)] // PageUp
    [InlineData(0x28, true)] // Down
    [InlineData(0x2D, true)] // Insert
    [InlineData(0x2E, true)] // Delete
    [InlineData(0x5B, true)] // LWin
    [InlineData(0x90, true)] // NumLock
    [InlineData(0xA3, true)] // RCtrl
    [InlineData(0xA5, true)] // RAlt
    [InlineData(0x41, false)] // A
    [InlineData(0x0D, false)] // Enter principal
    [InlineData(0x20, false)] // Space
    public void InputInjector_NeedsExtendedKey(ushort vk, bool expected)
    {
        Assert.Equal(expected, InputInjector.NeedsExtendedKey(vk));
    }

    [Fact]
    public void InputInjector_Input_Struct_Size_Matches_Win32()
    {
        var expected = IntPtr.Size == 8 ? 40 : 28;
        Assert.Equal(expected, InputInjector.InputSize);
    }

    [Fact]
    public void InputInjector_ReleaseAll_Without_Pressed_Input_DoesNotThrow()
    {
        InputInjector.ReleaseAll();
    }

    [Fact]
    public void Dxgi_Format_Mapping_Accepts_Bgra_And_Rgba()
    {
        Assert.True(DxgiCapturer.TryMapFormat(Format.B8G8R8A8_UNorm, out var swap1));
        Assert.False(swap1);

        Assert.True(DxgiCapturer.TryMapFormat(Format.R8G8B8A8_UNorm, out var swap2));
        Assert.True(swap2);

        Assert.False(DxgiCapturer.TryMapFormat(Format.R16G16B16A16_Float, out _));
    }

    [Fact]
    public void Dxgi_SwapRedBlue_Converts_Rgba_To_Bgra()
    {
        var data = new byte[] { 10, 20, 30, 255, 40, 50, 60, 128 };
        DxgiCapturer.SwapRedBlue(data);
        Assert.Equal(new byte[] { 30, 20, 10, 255, 60, 50, 40, 128 }, data);
    }

    [Fact]
    public void NatPmp_BuildMapRequest_Encodes_Ports_And_Lifetime()
    {
        var request = NatPmpPortMapper.BuildMapRequest(5000, 6000, 7200);
        Assert.Equal(12, request.Length);
        Assert.Equal(0, request[0]);
        Assert.Equal(2, request[1]);
        Assert.Equal(5000, (request[4] << 8) | request[5]);
        Assert.Equal(6000, (request[6] << 8) | request[7]);
        Assert.Equal(7200, (request[8] << 24) | (request[9] << 16) | (request[10] << 8) | request[11]);
    }

    [Fact]
    public void NatPmp_ParseMapResponse_Validates_Header()
    {
        var response = BuildMapResponse(0, 7071, 7200);
        var parsed = NatPmpPortMapper.ParseMapResponse(response);
        Assert.NotNull(parsed);
        Assert.Equal(0, parsed.Value.Result);
        Assert.Equal(7071, parsed.Value.ExternalPort);
        Assert.Equal(7200, parsed.Value.Lifetime);

        Assert.Null(NatPmpPortMapper.ParseMapResponse(new byte[15]));
        var badVersion = BuildMapResponse(0, 7071, 7200);
        badVersion[0] = 1;
        Assert.Null(NatPmpPortMapper.ParseMapResponse(badVersion));
        var badOpcode = BuildMapResponse(0, 7071, 7200);
        badOpcode[1] = 0x81;
        Assert.Null(NatPmpPortMapper.ParseMapResponse(badOpcode));
    }

    [Fact]
    public async Task NatPmp_Renew_Uses_Real_External_Port_And_Validates_Response()
    {
        byte[]? captured = null;
        var renewed = await NatPmpPortMapper.RenewAsync(
            IPAddress.Parse("192.168.1.1"), 7070, 7071, CancellationToken.None,
            (_, request, _, _) =>
            {
                captured = request;
                return Task.FromResult<byte[]?>(BuildMapResponse(0, 7071, 7200));
            });

        Assert.NotNull(renewed);
        Assert.NotNull(captured);
        Assert.Equal(7070, (captured![4] << 8) | captured[5]);
        Assert.Equal(7071, (captured[6] << 8) | captured[7]);
        Assert.Equal(7200, renewed.Value.Lifetime);

        // Error del router
        Assert.Null(await NatPmpPortMapper.RenewAsync(
            IPAddress.Parse("192.168.1.1"), 7070, 7071, CancellationToken.None,
            (_, _, _, _) => Task.FromResult<byte[]?>(BuildMapResponse(1, 7071, 7200))));

        // Puerto externo inesperado
        Assert.Null(await NatPmpPortMapper.RenewAsync(
            IPAddress.Parse("192.168.1.1"), 7070, 7071, CancellationToken.None,
            (_, _, _, _) => Task.FromResult<byte[]?>(BuildMapResponse(0, 9999, 7200))));

        // Lifetime 0
        Assert.Null(await NatPmpPortMapper.RenewAsync(
            IPAddress.Parse("192.168.1.1"), 7070, 7071, CancellationToken.None,
            (_, _, _, _) => Task.FromResult<byte[]?>(BuildMapResponse(0, 7071, 0))));
    }

    [Fact]
    public async Task UpnpMapping_DisposeAsync_Sends_DeletePortMapping()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var requestSignal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();
                    var buffer = new byte[4096];
                    using var received = new MemoryStream();
                    var headerEnd = -1;
                    var contentLength = 0;

                    while (true)
                    {
                        var read = await stream.ReadAsync(buffer);
                        if (read <= 0) break;
                        received.Write(buffer, 0, read);

                        if (headerEnd < 0)
                        {
                            var text = System.Text.Encoding.UTF8.GetString(
                                received.GetBuffer(), 0, (int)received.Length);
                            var index = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (index < 0) continue;
                            headerEnd = index + 4;
                            var headers = text[..index];
                            var lengthLine = headers
                                .Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                                .FirstOrDefault(line => line.StartsWith("Content-Length:",
                                    StringComparison.OrdinalIgnoreCase));
                            if (lengthLine is not null &&
                                int.TryParse(lengthLine.Split(':', 2)[1].Trim(), out var length))
                                contentLength = length;
                        }

                        if (received.Length >= headerEnd + contentLength) break;
                    }

                    requestSignal.TrySetResult(
                        System.Text.Encoding.UTF8.GetString(received.ToArray()));

                    var response = System.Text.Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");
                    await stream.WriteAsync(response);
                }
                catch (Exception ex)
                {
                    requestSignal.TrySetException(ex);
                }
            });

            var service = new UpnpService(
                new Uri($"http://127.0.0.1:{port}/ctl/IPConn"),
                "urn:schemas-upnp-org:service:WANIPConnection:1");
            var mapping = new UpnpMapping(service, 7071, "1.2.3.4");
            await mapping.DisposeAsync();

            var request = await requestSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("DeletePortMapping", request, StringComparison.Ordinal);
            Assert.Contains("<NewExternalPort>7071</NewExternalPort>", request, StringComparison.Ordinal);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void PrintBridge_IsPrintable_Does_Not_Confuse_Ancestor_Enviados_Folder()
    {
        var ancestor = Path.Combine(Path.GetTempPath(), "Enviados", "tiradas", "informe.pdf");
        Assert.True(PrintBridge.IsPrintable(ancestor));

        var sent = Path.Combine(Path.GetTempPath(), "tiradas", PrintBridge.SentFolderName, "informe.pdf");
        Assert.False(PrintBridge.IsPrintable(sent));
    }

    [Fact]
    public void PrintBridge_MoveToSent_Avoids_Collisions_And_Reports_Failure()
    {
        var folder = Path.Combine(Path.GetTempPath(), "midesk-print-" + Guid.NewGuid().ToString("N"));
        var sent = Path.Combine(folder, PrintBridge.SentFolderName);
        Directory.CreateDirectory(sent);

        try
        {
            var existing = Path.Combine(sent, "documento.pdf");
            File.WriteAllText(existing, "anterior");

            var first = Path.Combine(folder, "documento.pdf");
            File.WriteAllText(first, "primero");

            using var bridge = new PrintBridge(folder, _ => Task.CompletedTask);
            Assert.True(bridge.MoveToSent(first));
            Assert.False(File.Exists(first));
            Assert.Equal("anterior", File.ReadAllText(existing));

            var second = Path.Combine(folder, "documento.pdf");
            File.WriteAllText(second, "segundo");
            Assert.True(bridge.MoveToSent(second));
            Assert.False(File.Exists(second));

            var moved = Directory.GetFiles(sent);
            Assert.Equal(3, moved.Length);
            Assert.Contains(moved, file => File.ReadAllText(file) == "primero");
            Assert.Contains(moved, file => File.ReadAllText(file) == "segundo");

            var locked = Path.Combine(folder, "bloqueado.pdf");
            File.WriteAllText(locked, "bloqueado");
            using (var stream = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(bridge.MoveToSent(locked));
            }

            Assert.False(bridge.MoveToSent(Path.Combine(folder, "no-existe.pdf")));
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch { }
        }
    }

    [Fact]
    public void ClipboardNative_Roundtrips_Unicode()
    {
        var hadPrevious = ClipboardNative.TryGetText(out var previous);
        const string text = "Hola ñandú 你好 🚀";
        try
        {
            if (!ClipboardNative.TrySetText(text)) return; // entorno sin portapapeles

            Assert.True(ClipboardNative.TryGetText(out var read));
            Assert.Equal(text, read);
        }
        finally
        {
            if (hadPrevious) ClipboardNative.TrySetText(previous);
            else ClipboardNative.TrySetText("");
        }
    }

    [Fact]
    public void SystemActions_Known_And_Unknown_Actions()
    {
        Assert.True(SystemActions.IsKnownAction("lock"));
        Assert.True(SystemActions.IsKnownAction("sas"));
        Assert.False(SystemActions.IsKnownAction("hack"));
        Assert.True(SystemActions.SasAsUser);

        var result = SystemActions.Execute("hack");
        Assert.False(result.Ok);
        Assert.Contains("no reconocida", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VirtualPrinter_Validates_Local_Folder_And_Escapes_Script()
    {
        var local = Path.Combine(Path.GetTempPath(), "midesk-printer-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(Path.GetFullPath(local), VirtualPrinterService.ValidateFolder(local));

        Assert.Throws<InvalidOperationException>(() =>
            VirtualPrinterService.ValidateFolder(@"\\servidor\recurso\carpeta"));

        var script = VirtualPrinterService.BuildScript(
            "install", "Impresora de O'Brien", @"C:\temp\a'b.pdf", @"C:\temp\log.txt");
        Assert.Contains("$Action = 'install'", script, StringComparison.Ordinal);
        Assert.Contains("Impresora de O''Brien", script, StringComparison.Ordinal);
        Assert.Contains(@"C:\temp\a''b.pdf", script, StringComparison.Ordinal);
        Assert.DoesNotContain("param(", script, StringComparison.Ordinal);
    }

    [Fact]
    public void AudioEngine_Explicit_Device_Does_Not_Follow_Default_Changes()
    {
        Assert.True(AudioEngine.ShouldFollowDefault(active: true, explicitChoice: false));
        Assert.False(AudioEngine.ShouldFollowDefault(active: true, explicitChoice: true));
        Assert.False(AudioEngine.ShouldFollowDefault(active: false, explicitChoice: false));
    }

    [Fact]
    public void WakeOnLan_Computes_Directed_Broadcast()
    {
        var address = WakeOnLan.GetBroadcastAddress(
            IPAddress.Parse("192.168.1.10"), IPAddress.Parse("255.255.255.0"));
        Assert.Equal(IPAddress.Parse("192.168.1.255"), address);

        var address16 = WakeOnLan.GetBroadcastAddress(
            IPAddress.Parse("10.20.30.40"), IPAddress.Parse("255.255.0.0"));
        Assert.Equal(IPAddress.Parse("10.20.255.255"), address16);

        Assert.Null(WakeOnLan.GetBroadcastAddress(IPAddress.Parse("192.168.1.10"),
            IPAddress.Parse("255.255.255.0").MapToIPv6()));
    }

    private static byte[] BuildMapResponse(int result, int externalPort, int lifetime)
    {
        var response = new byte[16];
        response[0] = 0;
        response[1] = 0x82;
        response[2] = (byte)(result >> 8);
        response[3] = (byte)result;
        response[10] = (byte)(externalPort >> 8);
        response[11] = (byte)externalPort;
        response[12] = (byte)(lifetime >> 24);
        response[13] = (byte)(lifetime >> 16);
        response[14] = (byte)(lifetime >> 8);
        response[15] = (byte)lifetime;
        return response;
    }
}
