// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
#if WINDOWS
using System.Security.Cryptography;
#endif
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MiDesk.Services;

/// <summary>
/// Protege los secretos guardados en config.json (hash de la contraseña, sal y secreto 2FA).
/// En Windows se cifran con DPAPI del usuario actual; en el resto de plataformas se dejan
/// tal cual (su protección depende del sandbox del sistema). Los valores en claro del
/// formato antiguo se siguen leyendo: al siguiente guardado quedan cifrados.
/// </summary>
public static class SecretProtection
{
    private const string Prefix = "dpapi:";

    public static string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.StartsWith(Prefix, StringComparison.Ordinal)) return value;
#if WINDOWS
        try
        {
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(data);
        }
        catch (Exception ex)
        {
            // Sin DPAPI disponible se guarda tal cual, como hasta ahora.
            Log.Write("No se pudo cifrar un secreto: " + ex.Message);
            return value;
        }
#else
        return value;
#endif
    }

    public static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return value; // formato antiguo en claro
#if WINDOWS
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(value[Prefix.Length..]),
                null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception ex)
        {
            // Se devuelve el valor cifrado: nunca coincidirá con un hash calculado (falla cerrado).
            Log.Write("No se pudo descifrar un secreto guardado: " + ex.Message);
            return value;
        }
#else
        // Copiado de un Windows: aquí no se puede descifrar. Falla cerrado igual.
        return value;
#endif
    }
}

/// <summary>Cifra al escribir y descifra al leer, de forma transparente en config.json.</summary>
public sealed class ProtectedStringConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        SecretProtection.Unprotect(reader.GetString());

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(SecretProtection.Protect(value));
}
