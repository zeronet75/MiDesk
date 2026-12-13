# Activa o desactiva el relay del VPS en MiDesk.
# Solo modifica la entrada del VPS dentro de «Relays adicionales»:
# el relay principal (RelayHost) y los demás relays no se tocan.
#
#   .\vps-relay.ps1 status      muestra el estado actual
#   .\vps-relay.ps1 off         quita el VPS (por ejemplo, si lo archivas)
#   .\vps-relay.ps1 on          vuelve a añadirlo (cuando lo desarchives)
#
# Ejecútalo en cada equipo (PC y portátil) con MiDesk instalado.

param(
    [Parameter(Position = 0)]
    [ValidateSet('status', 'on', 'off')]
    [string]$Action = 'status',

    [string]$Endpoint = '46.183.117.181:443'
)

$ErrorActionPreference = 'Stop'

$configPath = Join-Path $env:APPDATA 'MiDesk\config.json'
if (-not (Test-Path $configPath)) {
    throw "No encuentro la configuración de MiDesk en $configPath"
}

$config = Get-Content $configPath -Raw | ConvertFrom-Json
$relays = @($config.ExtraRelays -split ',' |
    ForEach-Object { $_.Trim() } |
    Where-Object { $_ })

$present = $relays -contains $Endpoint
$others = @($relays | Where-Object { $_ -ne $Endpoint })

Write-Host "Relay principal : $($config.RelayHost):$($config.RelayPort)"
Write-Host "Adicionales     : $($others -join ', ')"
Write-Host "VPS ($Endpoint): $(if ($present) { 'incluido' } else { 'no incluido' })"

if ($Action -eq 'status') { return }

$changed = $false
if ($Action -eq 'off' -and $present) {
    $config.ExtraRelays = ($others -join ', ')
    $changed = $true
}
if ($Action -eq 'on' -and -not $present) {
    $config.ExtraRelays = ((@($others) + $Endpoint | Where-Object { $_ }) -join ', ')
    $changed = $true
}

if (-not $changed) {
    Write-Host 'Sin cambios.'
    return
}

# MiDesk guarda su configuración al cerrar, así que se para antes de escribir.
$proc = Get-Process MiDesk -ErrorAction SilentlyContinue | Select-Object -First 1
$exe = if ($proc) { $proc.Path } else { $null }
if ($proc) {
    Stop-Process -Id $proc.Id -Force
    Start-Sleep -Seconds 2
}

$config | ConvertTo-Json -Depth 6 | Set-Content $configPath -Encoding UTF8
Write-Host "Nuevos adicionales: $($config.ExtraRelays)"

if ($exe) {
    Start-Process $exe
    Write-Host 'MiDesk reiniciado.'
} else {
    Write-Host 'MiDesk no estaba abierto: inícialo para aplicar el cambio.'
}
