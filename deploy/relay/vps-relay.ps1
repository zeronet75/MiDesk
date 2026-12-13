# Activa o desactiva el relay del VPS en MiDesk y, opcionalmente, archiva o
# desarchiva el servidor en Clouding con su API.
#
#   .\vps-relay.ps1 status      relays configurados + estado del servidor
#   .\vps-relay.ps1 off         quita el relay y archiva el VPS (deja de cobrar RAM/CPU)
#   .\vps-relay.ps1 on          desarchiva el VPS, espera a que escuche y añade el relay
#
# Solo modifica la entrada del VPS en «Relays adicionales»: el relay principal
# (RelayHost) y los demás relays no se tocan.
#
# La clave API se guarda cifrada con DPAPI en %APPDATA%\MiDesk\clouding.key
# (crear en el portal: Cuenta -> API -> grupo «Operador»).
# Sin clave, el script solo cambia la configuración de MiDesk.

param(
    [Parameter(Position = 0)]
    [ValidateSet('status', 'on', 'off')]
    [string]$Action = 'status',

    [string]$Endpoint = 'vps.movileslaguna.com:443',
    [string]$ServerName = 'midesk-relay-01',
    [switch]$SkipCloud
)

$ErrorActionPreference = 'Stop'

$configPath = Join-Path $env:APPDATA 'MiDesk\config.json'
$keyPath = Join-Path $env:APPDATA 'MiDesk\clouding.key'
$apiBase = 'https://api.clouding.io/v1'

function Get-ApiKey {
    if (-not (Test-Path $keyPath)) { return $null }
    $sec = Get-Content $keyPath | ConvertTo-SecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

$apiKey = if ($SkipCloud) { $null } else { Get-ApiKey }

function Invoke-Api([string]$Method, [string]$Path) {
    $headers = @{ 'X-API-KEY' = $apiKey }
    return Invoke-RestMethod -Method $Method -Uri "$apiBase$Path" -Headers $headers -TimeoutSec 30
}

function Get-Server {
    if (-not $apiKey) { return $null }
    $list = Invoke-Api 'GET' '/servers'
    return $list.servers | Where-Object { $_.name -eq $ServerName } | Select-Object -First 1
}

function Wait-Server([string]$Wanted, [int]$TimeoutSeconds) {
    # Wanted: 'archived' o 'active'. Devuelve $true si llega al estado.
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $s = Get-Server
        if ($s) {
            $state = "$($s.status)/$($s.powerState)"
            $match = if ($Wanted -eq 'archived') { $state -match 'Archiv' } else { $state -match 'Active' -and $state -match 'Running' }
            if ($match) { return $true }
            Write-Host "  estado: $state ..."
        }
        Start-Sleep -Seconds 5
    }
    return $false
}

function Wait-Port([int]$TimeoutSeconds) {
    $parts = $Endpoint.Split(':')
    $host_ = $parts[0]
    $port = [int]$parts[1]
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (Test-NetConnection -ComputerName $host_ -Port $port -InformationLevel Quiet -WarningAction SilentlyContinue) {
            return $true
        }
        Start-Sleep -Seconds 5
    }
    return $false
}

$config = Get-Content $configPath -Raw | ConvertFrom-Json
$relays = @($config.ExtraRelays -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$present = $relays -contains $Endpoint
$others = @($relays | Where-Object { $_ -ne $Endpoint })

Write-Host "Relay principal : $($config.RelayHost):$($config.RelayPort)"
Write-Host "Adicionales     : $($others -join ', ')"
Write-Host "VPS ($Endpoint): $(if ($present) { 'incluido' } else { 'no incluido' })"

$server = Get-Server
if ($server) {
    Write-Host "Clouding        : $($server.name) [$($server.status)/$($server.powerState)] $($server.publicIp)"
} elseif (-not $SkipCloud) {
    Write-Host "Clouding        : sin clave API (solo se cambia la configuración)"
}

if ($Action -eq 'status') { return }

function Restart-MiDesk {
    $proc = Get-Process MiDesk -ErrorAction SilentlyContinue | Select-Object -First 1
    $exe = if ($proc) { $proc.Path } else { $null }
    if ($proc) {
        Stop-Process -Id $proc.Id -Force
        Start-Sleep -Seconds 2
    }
    $config | ConvertTo-Json -Depth 6 | Set-Content $configPath -Encoding UTF8
    Write-Host "Relays de MiDesk: $($config.ExtraRelays)"
    if ($exe) { Start-Process $exe; Write-Host 'MiDesk reiniciado.' }
    else { Write-Host 'MiDesk no estaba abierto: inícialo para aplicar el cambio.' }
}

if ($Action -eq 'off') {
    if ($present) {
        $config.ExtraRelays = ($others -join ', ')
        Restart-MiDesk
    } else {
        Write-Host 'El relay no estaba en la lista; no se toca la configuración.'
    }

    if ($apiKey -and $server) {
        if (Wait-Server 'archived' 5) {
            Write-Host 'El servidor ya estaba archivado.'
        } else {
            Write-Host 'Archivando el servidor...'
            Invoke-Api 'POST' "/servers/$($server.id)/archive" | Out-Null
            if (Wait-Server 'archived' 240) { Write-Host 'Servidor archivado.' }
            else { Write-Host 'No se pudo confirmar el archivado (revisa el panel).' }
        }
    }
    return
}

if ($Action -eq 'on') {
    if ($apiKey -and $server) {
        if ("$($server.status)/$($server.powerState)" -match 'Archiv') {
            Write-Host 'Desarchivando el servidor...'
            Invoke-Api 'POST' "/servers/$($server.id)/unarchive" | Out-Null
            if (-not (Wait-Server 'active' 420)) { Write-Host 'El servidor no llegó a estado activo.'; return }
        }
        Write-Host 'Esperando a que el relay escuche...'
        if (-not (Wait-Port 300)) { Write-Host "El puerto $Endpoint no responde todavía."; return }
    }

    if (-not $present) {
        $config.ExtraRelays = ((@($others) + $Endpoint | Where-Object { $_ }) -join ', ')
        Restart-MiDesk
    } else {
        Write-Host 'El relay ya estaba en la lista.'
    }
    return
}
