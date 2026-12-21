// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text.Json;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class SecretProtectionTests
{
    [Fact]
    public void Un_secreto_se_protege_y_se_recupera()
    {
        var hash = "abc123XYZ+/=";
        Assert.Equal(hash, SecretProtection.Unprotect(SecretProtection.Protect(hash)));
    }

    [Fact]
    public void Los_valores_en_claro_del_formato_antiguo_se_siguen_leyendo()
    {
        Assert.Equal("hash-antiguo", SecretProtection.Unprotect("hash-antiguo"));
    }

    [Fact]
    public void Un_valor_cifrado_que_no_se_puede_descifrar_no_se_convierte_en_vacio()
    {
        // Falla cerrado: nunca "" (eso desactivaría la contraseña de acceso).
        Assert.NotEqual("", SecretProtection.Unprotect("dpapi:no-es-base64"));
    }

    [Fact]
    public void La_configuracion_guarda_los_secretos_protegidos_y_los_lee_igual()
    {
        var cfg = new AppConfig { PasswordHash = "hash", PasswordSalt = "sal", TwoFactorSecret = "JBSWY3DP" };

        var json = JsonSerializer.Serialize(cfg);
        var back = JsonSerializer.Deserialize<AppConfig>(json)!;

        Assert.Equal("hash", back.PasswordHash);
        Assert.Equal("sal", back.PasswordSalt);
        Assert.Equal("JBSWY3DP", back.TwoFactorSecret);
        // En disco no queda el secreto en claro.
        Assert.DoesNotContain("\"hash\"", json);
        Assert.DoesNotContain("\"JBSWY3DP\"", json);
    }
}
