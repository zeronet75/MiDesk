# Firma MiDesk y su instalador con un certificado de firma de código propio.
#
#   .\Sign-MiDesk.ps1 -Exe publish\win-x64\MiDesk.exe,publish\installer\MiDesk-0.1.0-win-x64-setup.exe
#
# La primera vez crea el certificado autofirmado en el almacén del usuario
# (Cert:\CurrentUser\My) y exporta la parte pública a MiDesk-CodeSigning.cer,
# que es la que el instalador añade a los almacenes de confianza del equipo.
# La clave privada nunca sale del almacén del usuario.

param(
    [string[]]$Exe = @('publish\win-x64\MiDesk.exe'),
    [string]$Subject = 'CN=Juan Ramon Martin, E=zerotools@hotmail.com, O=MiDesk',
    [string]$Timestamp = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$cerPath = Join-Path $PSScriptRoot 'MiDesk-CodeSigning.cer'

$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $Subject -and $_.HasPrivateKey } |
    Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) {
    Write-Host 'Creando certificado de firma de código…'
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject `
        -FriendlyName 'MiDesk Code Signing' -CertStoreLocation Cert:\CurrentUser\My `
        -NotAfter (Get-Date).AddYears(5)
}

Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
Write-Host "Certificado: $($cert.Thumbprint) ($($cert.Subject))"
Write-Host "Certificado público: $cerPath"

foreach ($item in $Exe) {
    $path = if (Test-Path $item) { $item } else { Join-Path $root $item }
    if (-not (Test-Path $path)) { Write-Warning "No existe: $path"; continue }
    $result = Set-AuthenticodeSignature -FilePath $path -Certificate $cert -TimestampServer $Timestamp
    Write-Host ("Firmado {0}: {1}" -f (Split-Path $path -Leaf), $result.Status)
}
