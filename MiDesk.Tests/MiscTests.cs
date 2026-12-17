// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class MiscTests
{
    [Fact]
    public void StartupCommand_Quotes_Exe_And_Uses_Tray()
    {
        var command = StartupService.BuildCommand(@"C:\Program Files\MiDesk\MiDesk.exe");
        Assert.Equal("\"C:\\Program Files\\MiDesk\\MiDesk.exe\" --tray", command);
    }

    [Fact]
    public void WakeOnLan_Builds_Magic_Packet()
    {
        var packet = WakeOnLan.BuildPacket("AA-BB-CC-DD-EE-FF");

        Assert.Equal(102, packet.Length);
        for (var i = 0; i < 6; i++) Assert.Equal(0xFF, packet[i]);

        for (var repeat = 0; repeat < 16; repeat++)
        {
            var offset = 6 + repeat * 6;
            Assert.Equal(0xAA, packet[offset]);
            Assert.Equal(0xBB, packet[offset + 1]);
            Assert.Equal(0xCC, packet[offset + 2]);
            Assert.Equal(0xDD, packet[offset + 3]);
            Assert.Equal(0xEE, packet[offset + 4]);
            Assert.Equal(0xFF, packet[offset + 5]);
        }

        Assert.Throws<ArgumentException>(() => WakeOnLan.BuildPacket("no-es-mac"));
    }
}
