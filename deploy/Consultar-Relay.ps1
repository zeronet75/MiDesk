# Consulta los registros de los relays de MiDesk (PC, Zorin y VPS).
#
#   .\Consultar-Relay.ps1 -Id "536 213 629"      # todo lo de un equipo ese día
#   .\Consultar-Relay.ps1 -Devices               # qué equipos se conectaron
#   .\Consultar-Relay.ps1 -Devices -Date 2026-12-21
#   .\Consultar-Relay.ps1 -Id 498539348 -Hosts Zorin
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
    [string]$Id = '',
    [switch]$Devices,
    [string]$Date = (Get-Date -Format 'yyyy-MM-dd'),
    [ValidateSet('PC', 'Zorin', 'VPS')][string[]]$Hosts = @('PC', 'Zorin', 'VPS'),
    [string]$ZorinSsh = 'portatilzero@192.168.1.46',
    [string]$ZorinKey = "$env:USERPROFILE\.ssh\id_ed25519",
    [string]$ZorinUnit = 'midesk-relay',
    [string]$VpsSsh = $(if ($env:MIDESK_VPS_SSH) { $env:MIDESK_VPS_SSH } else { 'root@46.183.117.181' }),
    [string]$VpsKey = $(if ($env:MIDESK_VPS_KEY) { $env:MIDESK_VPS_KEY } else { "$env:USERPROFILE\.ssh\clouding_midesk_rsa" }),
    [string]$VpsUnit = $(if ($env:MIDESK_VPS_UNIT) { $env:MIDESK_VPS_UNIT } else { 'midesk-relay' }),
    # Correspondencia ID -> nombre de equipo. Es local (no se sube al repo).
    [string]$NamesFile = "$env:APPDATA\MiDesk\device-names.json"
)

$ErrorActionPreference = 'Stop'
$hasId = -not [string]::IsNullOrWhiteSpace($Id)
if (-not $hasId -and -not $Devices)
{
    throw "Indica -Id <equipo> o -Devices (listar los equipos del día)."
}
# El ID se admite con espacios («536 213 629»).
$id = ($Id -replace '\s', '')
if ($hasId -and $id -notmatch '^\d{6,12}$')
{
    throw "ID no válido: '$Id' (se esperan 6-12 dígitos)."
}

# Nombres de equipo: fichero local (por privacidad no se guardan en el repo).
$deviceNames = @{}
if (Test-Path $NamesFile)
{
    (Get-Content $NamesFile -Raw | ConvertFrom-Json).PSObject.Properties |
        ForEach-Object { $deviceNames[$_.Name] = [string]$_.Value }
}
function Format-Device([string]$deviceId)
{
    if ($deviceNames.ContainsKey($deviceId)) { return "$deviceId ($($deviceNames[$deviceId]))" }
    return $deviceId
}

# Líneas del día por relay: nombre -> líneas en orden cronológico.
$sources = [ordered]@{}

function Get-JournalLines([string]$sshTarget, [string]$key, [string]$unit)
{
    $remote = "journalctl -u $unit --since '$Date 00:00' --until '$Date 23:59' --no-pager 2>/dev/null"
    $sshArgs = @('-o', 'BatchMode=yes', '-o', 'ConnectTimeout=8')
    if (-not [string]::IsNullOrWhiteSpace($key)) { $sshArgs += @('-i', $key) }
    $sshArgs += @($sshTarget, $remote)
    return @(& ssh @sshArgs 2>$null)
}

# ---------- PC ----------
if ($Hosts -contains 'PC')
{
    $lines = @()
    foreach ($file in @("$env:ProgramData\MiDeskRelay\relay.log", "$env:ProgramData\MiDeskRelay\relay.log.old"))
    {
        if (-not (Test-Path $file)) { continue }
        $lines += Get-Content $file | Where-Object { $_ -match "^$Date" }
    }
    $sources["PC (C:\ProgramData\MiDeskRelay\relay.log)"] = $lines
}

# ---------- Zorin ----------
if ($Hosts -contains 'Zorin')
{
    try { $lines = Get-JournalLines $ZorinSsh $ZorinKey $ZorinUnit }
    catch { $lines = @("(error: no se pudo consultar por SSH: $($_.Exception.Message))") }
    $sources["Zorin ($ZorinSsh · journal $ZorinUnit)"] = $lines
}

# ---------- VPS ----------
if ($Hosts -contains 'VPS')
{
    if ([string]::IsNullOrWhiteSpace($VpsSsh))
    {
        $lines = @('(sin configurar: define MIDESK_VPS_SSH = usuario@host y, si hace falta, MIDESK_VPS_KEY)')
    }
    else
    {
        try { $lines = Get-JournalLines $VpsSsh $VpsKey $VpsUnit }
        catch { $lines = @("(error: no se pudo consultar por SSH: $($_.Exception.Message))") }
    }
    $sources["VPS ($VpsSsh · journal $VpsUnit)"] = $lines
}

# ---------- Salida ----------
if ($hasId) { "Equipo: $(Format-Device $id) · $Date`n" }
foreach ($name in $sources.Keys)
{
    "== $name"
    $lines = $sources[$name]

    if (-not $Devices)
    {
        $matches = $lines | Where-Object { $_ -match [regex]::Escape($id) }
        if ($matches.Count -eq 0)
        {
            "   (sin registros de $id el $Date)"
            continue
        }
        $matches | ForEach-Object { "   $_" }
        continue
    }

    # Qué equipos aparecen ese día: primera y última vez y número de eventos.
    $events = foreach ($line in $lines)
    {
        if ($line -match '\[REG\] (\d{6,12})(.*)$')
        {
            $rest = $Matches[2]
            [pscustomobject]@{
                Id = $Matches[1]
                Hora = ([regex]::Match($line, '\d{2}:\d{2}:\d{2}')).Value
                Evento = if ($rest -match 'desconectado') { 'desconectado' } else { 'conectado' }
            }
        }
    }
    $events = @($events)
    if ($events.Count -eq 0)
    {
        "   (sin equipos registrados el $Date)"
        continue
    }
    $events | Group-Object Id | Sort-Object Name | ForEach-Object {
        $group = $_.Group
        "   {0}  primera {1}  última {2}  eventos {3}" -f (Format-Device $_.Name), $group[0].Hora, $group[-1].Hora, $group.Count
    }
}
