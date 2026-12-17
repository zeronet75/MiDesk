// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class IdentityTests
{
    [Fact]
    public void NormalizeId_Removes_Separators_And_Validates()
    {
        Assert.Equal("123456789", IdentityService.NormalizeId("123 456 789"));
        Assert.Equal("123456789", IdentityService.NormalizeId("123-456-789"));
        Assert.Equal("123456789", IdentityService.NormalizeId(" 123.456.789 "));
        Assert.True(IdentityService.IsValidId("123 456 789"));
        Assert.False(IdentityService.IsValidId("abc"));
        Assert.False(IdentityService.IsValidId("123"));
    }

    [Fact]
    public void KnownHosts_First_Use_Match_And_Change()
    {
        var id = "9" + Random.Shared.Next(100_000_000, 999_999_999);
        var first = new string('a', 64);
        var second = new string('b', 64);

        try
        {
            KnownHosts.Remove("id:" + id);

            // Primer uso: no hay huella guardada, no debe lanzar.
            KnownHosts.RequireUnchanged(id, first);

            KnownHosts.Set("id:" + id, first);
            KnownHosts.RequireUnchanged(id, first);

            var ex = Assert.Throws<InvalidOperationException>(() => KnownHosts.RequireUnchanged(id, second));
            Assert.Contains("ha cambiado", ex.Message);
        }
        finally
        {
            KnownHosts.Remove("id:" + id);
        }
    }
}
