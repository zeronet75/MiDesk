# Compila el instalador de MiDesk firmado: publica, firma el exe, genera el
# instalador con Inno Setup y firma el setup.
#
#   .\Build-Installer.ps1 -Version 0.1.0

param([string]$Version = '0.1.0')

$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$iscc = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
$publishDir = Join-Path $root 'publish\win-x64'
$sign = Join-Path $PSScriptRoot 'Sign-MiDesk.ps1'

if (-not (Test-Path $iscc)) { throw "No encuentro Inno Setup: $iscc" }
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

Write-Host 'Publicando MiDesk…'
dotnet publish (Join-Path $root 'MiDesk\MiDesk.csproj') -c Release -r win-x64 --self-contained true -o $publishDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish falló' }

& $sign -Exe (Join-Path $publishDir 'MiDesk.exe')

$thumb = (Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -like 'CN=Juan Ramon Martin*' -and $_.HasPrivateKey } |
    Sort-Object NotAfter -Descending | Select-Object -First 1).Thumbprint

Write-Host 'Compilando el instalador…'
& $iscc "/DSourceDir=$publishDir" "/DAppVersion=$Version" "/DCertThumb=$thumb" (Join-Path $PSScriptRoot 'MiDesk.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC falló' }

$setup = Join-Path $root "publish\installer\MiDesk-$Version-win-x64-setup.exe"
& $sign -Exe $setup
Write-Host "Instalador listo: $setup"
