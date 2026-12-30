// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class AuthThrottleTests
{
    [Theory]
    [InlineData("relay:abc123", "relay")]
    [InlineData("relay:otro-token-distinto", "relay")]
    [InlineData("label:relay:abc123", "relay")]
    [InlineData("192.168.1.5:54321", "192.168.1.5")]
    [InlineData("udp:192.168.1.5:7070", "192.168.1.5")]
    [InlineData("udp:[::1]:7070", "::1")]
    [InlineData("[2001:db8::1]:443", "2001:db8::1")]
    public void KeyFor_Normalizes_Addresses_And_Groups_Relay_Attempts(string label, string expected)
    {
        Assert.Equal(expected, AuthThrottle.KeyFor(label));
    }

    [Fact]
    public void Relay_Attempts_With_Different_Tokens_Share_The_Block()
    {
        var throttle = new AuthThrottle();
        // Cada intento por relay trae un token nuevo (RelayClient "relay:" + token).
        for (var i = 0; i < 5; i++)
        {
            throttle.RegisterFailure(AuthThrottle.KeyFor("relay:token-" + i));
        }

        Assert.True(throttle.IsBlocked(AuthThrottle.KeyFor("relay:token-nuevo")));
        Assert.False(throttle.IsBlocked(AuthThrottle.KeyFor("192.168.1.50:1111")));
        Assert.False(throttle.IsBlocked(AuthThrottle.KeyFor("otro:equipo")));
    }

    [Fact]
    public void Reset_Clears_The_Block()
    {
        var throttle = new AuthThrottle();
        var key = AuthThrottle.KeyFor("relay:abc");
        for (var i = 0; i < 5; i++) throttle.RegisterFailure(key);
        Assert.True(throttle.IsBlocked(key));
        throttle.Reset(key);
        Assert.False(throttle.IsBlocked(key));
    }
}
