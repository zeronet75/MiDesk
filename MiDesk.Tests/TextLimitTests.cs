// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class TextLimitTests
{
    [Fact]
    public void ClampText_Truncates_And_Preserves_Small_Text()
    {
        Assert.Equal("hola", RemoteGuest.ClampText("hola"));
        Assert.Equal("", RemoteGuest.ClampText(null));
        var big = new string('a', Protocol.MaxTextChars + 100);
        Assert.Equal(Protocol.MaxTextChars, RemoteGuest.ClampText(big).Length);
    }

    [Fact]
    public void MaxTextChars_Leaves_Room_Under_DefaultMaxJson()
    {
        Assert.True(Protocol.MaxTextChars < Protocol.DefaultMaxJson / 4);
    }
}
