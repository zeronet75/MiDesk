# Consulta los registros de los relays de MiDesk (PC, Zorin y VPS) para un
# equipo y un día, y los muestra agrupados por relay.
#
#   .\Consultar-Relay.ps1 -Id "536 213 629"
#   .\Consultar-Relay.ps1 -Id 498539348 -Date 2026-12-21 -Hosts Zorin
#
# El relay del PC escribe en C:\ProgramData\MiDeskRelay\relay.log (servicio
# «MiDesk Relay»). El del Zorin va al journal de systemd (midesk-relay).
# El del VPS corre como midesk-relay.service en root@46.183.117.181 con la
# clave ~/.ssh/clouding_midesk_rsa (todo se puede cambiar por parámetros).
#
# OJO con las horas: cada relay usa la zona horaria de su equipo. El PC está en
# UTC y el VPS en Europe/Madrid (+1 h en invierno), así que sus líneas del VPS
# van una hora por delante de las del PC.

param(
    [Parameter(Mandatory)][string]$Id,
    [string]$Date = (Get-Date -Format 'yyyy-MM-dd'),
    [ValidateSet('PC', 'Zorin', 'VPS')][string[]]$Hosts = @('PC', 'Zorin', 'VPS'),
    [string]$ZorinSsh = 'portatilzero@192.168.1.46',
    [string]$ZorinKey = "$env:USERPROFILE\.ssh\id_ed25519",
    [string]$ZorinUnit = 'midesk-relay',
    [string]$VpsSsh = $(if ($env:MIDESK_VPS_SSH) { $env:MIDESK_VPS_SSH } else { 'root@46.183.117.181' }),
    [string]$VpsKey = $(if ($env:MIDESK_VPS_KEY) { $env:MIDESK_VPS_KEY } else { "$env:USERPROFILE\.ssh\clouding_midesk_rsa" }),
    [string]$VpsUnit = $(if ($env:MIDESK_VPS_UNIT) { $env:MIDESK_VPS_UNIT } else { 'midesk-relay' })
)

$ErrorActionPreference = 'Stop'
# El ID se admite con espacios («536 213 629»).
$id = ($Id -replace '\s', '')
if ($id -notmatch '^\d{6,12}$')
{
    throw "ID no válido: '$Id' (se esperan 6-12 dígitos)."
}

function Show-RelayLog([string]$name, [string[]]$lines)
{
    "== $name"
    if ($lines.Count -eq 0)
    {
        "   (sin registros de $id el $Date)"
        return
    }
    $lines | ForEach-Object { "   $_" }
}

# ---------- PC ----------
if ($Hosts -contains 'PC')
{
    $lines = @()
    foreach ($file in @("$env:ProgramData\MiDeskRelay\relay.log", "$env:ProgramData\MiDeskRelay\relay.log.old"))
    {
        if (-not (Test-Path $file)) { continue }
        $lines += Get-Content $file | Where-Object { $_ -match [regex]::Escape($id) -and $_ -match "^$Date" }
    }
    Show-RelayLog "PC (C:\ProgramData\MiDeskRelay\relay.log)" $lines
}

# ---------- Zorin ----------
if ($Hosts -contains 'Zorin')
{
    $lines = @()
    try
    {
        $remote = "journalctl -u $ZorinUnit --since '$Date 00:00' --until '$Date 23:59' --no-pager 2>/dev/null | grep $id"
        $sshArgs = @('-i', $ZorinKey, '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=8', $ZorinSsh, $remote)
        $lines = @(& ssh @sshArgs 2>$null)
    }
    catch
    {
        $lines = @("(error: no se pudo consultar por SSH: $($_.Exception.Message))")
    }
    Show-RelayLog "Zorin ($ZorinSsh · journal $ZorinUnit)" $lines
}

# ---------- VPS ----------
if ($Hosts -contains 'VPS')
{
    $lines = @()
    if ([string]::IsNullOrWhiteSpace($VpsSsh))
    {
        $lines = @('(sin configurar: define MIDESK_VPS_SSH = usuario@host y, si hace falta, MIDESK_VPS_KEY)')
    }
    else
    {
        try
        {
            $remote = "journalctl -u $VpsUnit --since '$Date 00:00' --until '$Date 23:59' --no-pager 2>/dev/null | grep $id"
            $sshArgs = @('-o', 'BatchMode=yes', '-o', 'ConnectTimeout=8')
            if (-not [string]::IsNullOrWhiteSpace($VpsKey)) { $sshArgs += @('-i', $VpsKey) }
            $sshArgs += @($VpsSsh, $remote)
            $lines = @(& ssh @sshArgs 2>$null)
        }
        catch
        {
            $lines = @("(error: no se pudo consultar por SSH: $($_.Exception.Message))")
        }
    }
    Show-RelayLog "VPS ($VpsSsh · journal $VpsUnit)" $lines
}
