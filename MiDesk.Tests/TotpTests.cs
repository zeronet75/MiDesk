// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class TotpTests
{
    // "12345678901234567890" en base32.
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Fact]
    public void Compute_Matches_Rfc6238_Vector()
    {
        var code = TotpService.Compute(RfcSecret, DateTime.UnixEpoch.AddSeconds(59));
        Assert.Equal("287082", code);
    }

    [Fact]
    public void Verify_Accepts_Window_And_Rejects_Wrong_Code()
    {
        var now = DateTime.UtcNow;
        var code = TotpService.Compute(RfcSecret, now);

        Assert.True(TotpService.Verify(RfcSecret, code, now));
        Assert.True(TotpService.Verify(RfcSecret, code, now.AddSeconds(30)));
        Assert.False(TotpService.Verify(RfcSecret, "000000", now));
        Assert.False(TotpService.Verify("", code, now));
        Assert.False(TotpService.Verify(RfcSecret, "123", now));
    }

    [Fact]
    public void NewSecret_Is_Base32_Unique_And_Verifiable()
    {
        var first = TotpService.NewSecret();
        var second = TotpService.NewSecret();

        Assert.NotEqual(first, second);
        Assert.All(first, c => Assert.Contains(c, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"));

        var now = DateTime.UtcNow;
        Assert.True(TotpService.Verify(first, TotpService.Compute(first, now), now));
    }
}
