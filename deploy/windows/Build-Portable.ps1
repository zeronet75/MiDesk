# Crea la versión portable de MiDesk (ZIP autocontenido y autoactualizable).
#
#   .\Build-Portable.ps1 -Version 0.1.0
#
# El ZIP incluye «portable.txt»: al existir, MiDesk se actualiza descargando el
# ZIP del release en vez de ejecutar el instalador.

param([string]$Version = '0.1.0')

$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$publishDir = Join-Path $root 'publish\win-x64'
$outDir = Join-Path $root 'publish\portable'
$zip = Join-Path $outDir "MiDesk-$Version-win-x64-portable.zip"

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
Write-Host 'Publicando MiDesk…'
dotnet publish (Join-Path $root 'MiDesk\MiDesk.csproj') -c Release -r win-x64 --self-contained true -o $publishDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish falló' }

& (Join-Path $PSScriptRoot 'Sign-MiDesk.ps1') -Exe (Join-Path $publishDir 'MiDesk.exe')

New-Item $outDir -ItemType Directory -Force | Out-Null
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$publishDir\*" -DestinationPath $zip

$marker = Join-Path $outDir 'portable.txt'
'Versión portable de MiDesk. Se actualiza sola con el ZIP del release.' | Set-Content $marker -Encoding UTF8
Compress-Archive -Path $marker -Update -DestinationPath $zip
Remove-Item $marker -Force

Write-Host "Portable listo: $zip"
Get-Item $zip | Select-Object Name, Length
