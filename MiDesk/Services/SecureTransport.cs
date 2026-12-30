// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiDesk.Services;

/// <summary>
/// Cifra el canal (LAN o relay) con TLS y fija el certificado del par por huella
/// SHA-256. El certificado es autofirmado por equipo: la huella se publica junto al
/// ID (descubrimiento/relay) y el invitado la exige; si no coincide, se aborta.
/// </summary>
public static class SecureTransport
{
    /// <summary>Nombre TLS compartido por certificado y TargetHost (evita cadenas mágicas).</summary>
    public const string TlsCommonName = "MiDesk";

    private static X509Certificate2? _cert;
    private static readonly object Gate = new();

    private static string CertPath => Path.Combine(ConfigStore.DataDir, "midesk.pfx");

    private static X509KeyStorageFlags KeyFlags =>
        OperatingSystem.IsWindows()
            ? X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable
            : X509KeyStorageFlags.Exportable;

    private static X509Certificate2 LoadCertificate(string path)
    {
#if NET9_0_OR_GREATER
        return X509CertificateLoader.LoadPkcs12FromFile(path, null, KeyFlags);
#else
#pragma warning disable SYSLIB0057
        return new X509Certificate2(path, (string?)null, KeyFlags);
#pragma warning restore SYSLIB0057
#endif
    }

    public static X509Certificate2 Certificate
    {
        get
        {
            lock (Gate)
            {
                if (_cert is not null) return _cert;
                Directory.CreateDirectory(ConfigStore.DataDir);

                if (File.Exists(CertPath))
                {
                    try
                    {
                        _cert = LoadCertificate(CertPath);
                        return _cert;
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Certificado ilegible, se regenera: " + ex.Message);
                        try { File.Delete(CertPath); } catch { }
                    }
                }

                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest("CN=" + TlsCommonName, rsa,
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(
                    new X509BasicConstraintsExtension(false, false, 0, false));
                request.CertificateExtensions.Add(
                    new X509KeyUsageExtension(
                        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                request.CertificateExtensions.Add(
                    new X509EnhancedKeyUsageExtension(
                        new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

                var cert = request.CreateSelfSigned(
                    DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(5));
                File.WriteAllBytes(CertPath, cert.Export(X509ContentType.Pfx));
                ConfigStore.RestrictFile(CertPath);

                // Reimportar: Schannel no admite claves efímeras; así la clave queda persistida.
                _cert = LoadCertificate(CertPath);
                return _cert;
            }
        }
    }

    /// <summary>Huella SHA-256 (hex, minúsculas, sin separadores) del certificado.</summary>
    public static string Fingerprint(X509Certificate cert) =>
        Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant();

    public static string LocalFingerprint => Fingerprint(Certificate);

    /// <summary>Certificado público del equipo (DER en base64) para que el relay verifique la firma.</summary>
    public static string PublicCertificateBase64 =>
        Convert.ToBase64String(Certificate.Export(X509ContentType.Cert));

    /// <summary>Firma datos con la clave privada del certificado del equipo (prueba de identidad).</summary>
    public static byte[] Sign(byte[] data)
    {
        using var rsa = Certificate.GetRSAPrivateKey()
            ?? throw new InvalidOperationException("El certificado del equipo no tiene clave privada RSA.");
        return rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static string NormalizeFingerprint(string value) =>
        new string(value.Where(Uri.IsHexDigit).ToArray()).ToLowerInvariant();

    public static bool IsValidFingerprint(string value) =>
        NormalizeFingerprint(value).Length == 64;

    public static async Task<SslStream> ServerAsync(Stream inner, CancellationToken ct = default)
    {
        var ssl = new SslStream(inner, false);
        try
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = Certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, ct);
            return ssl;
        }
        catch
        {
            ssl.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Conecta exigiendo la huella esperada. Nunca se acepta un certificado distinto,
    /// caducado o sin nombre válido; solo se tolera la raíz no confiable (autofirmado).
    /// </summary>
    public static async Task<SslStream> ClientAsync(Stream inner, string expectedFingerprint,
        CancellationToken ct = default)
    {
        if (!IsValidFingerprint(expectedFingerprint))
            throw new ArgumentException(
                "Falta la huella SHA-256 del certificado del equipo remoto (64 caracteres hex).",
                nameof(expectedFingerprint));

        var expected = NormalizeFingerprint(expectedFingerprint);

        var ssl = new SslStream(inner, false, (_, certificate, _, errors) =>
        {
            if (certificate is null) return false;
            if ((errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0) return false;
            // No se rechaza por RemoteCertificateNameMismatch del proveedor: algunos
            // (Android) exigen SAN y rechazarían el certificado autofirmado CN=MiDesk.
            // El nombre se comprueba explícitamente justo debajo.

            // Ventana de validez explícita (no depender solo del proveedor).
            var cert2 = certificate as X509Certificate2 ?? new X509Certificate2(certificate);
            var now = DateTime.Now;
            if (now < cert2.NotBefore.ToLocalTime() || now > cert2.NotAfter.ToLocalTime())
                return false;

            // Nombre esperado, independiente de cómo lo interprete el proveedor TLS.
            var name = cert2.GetNameInfo(X509NameType.DnsName, false);
            if (!string.Equals(name, TlsCommonName, StringComparison.OrdinalIgnoreCase))
                return false;

            var actual = Fingerprint(certificate);
            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(actual),
                System.Text.Encoding.ASCII.GetBytes(expected));
        });

        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = TlsCommonName,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, ct);
        }
        catch (AuthenticationException ex)
        {
            ssl.Dispose();
            throw new AuthenticationException(
                "El certificado del equipo remoto no coincide o no es válido. " +
                "No se ha establecido la conexión.", ex);
        }
        catch
        {
            ssl.Dispose();
            throw;
        }

        // Comprobación final por si el proveedor no invocó el callback.
        if (ssl.RemoteCertificate is null || Fingerprint(ssl.RemoteCertificate) != expected)
        {
            ssl.Dispose();
            throw new AuthenticationException(
                "El certificado del equipo remoto no coincide. No se ha establecido la conexión.");
        }

        return ssl;
    }
}
