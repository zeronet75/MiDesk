$ErrorActionPreference = 'Stop'

$src  = "D:\Proyecto test\publish\relay-win"
$dst  = "C:\Program Files\MiDeskRelay"
$svc  = "MiDeskRelay"
$port = 7080

Write-Host "Instalando el relay como servicio de Windows..."

# Quitar una instalación previa si existe
$prev = Get-Service -Name $svc -ErrorAction SilentlyContinue
if ($prev) {
    Write-Host "Deteniendo servicio existente..."
    Stop-Service -Name $svc -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    & sc.exe delete $svc | Out-Null
    Start-Sleep -Seconds 2
}

# Copiar los binarios
New-Item -ItemType Directory -Force -Path $dst | Out-Null
Copy-Item -Path (Join-Path $src '*') -Destination $dst -Recurse -Force

$exe = Join-Path $dst 'MiDesk.Relay.exe'
if (-not (Test-Path $exe)) { throw "No se encontró $exe" }
Write-Host "Binarios copiados en $dst"

# Crear el servicio (LocalSystem, arranque automático)
$binPath = '"' + $exe + '" --service ' + $port
New-Service -Name $svc -BinaryPathName $binPath -StartupType Automatic `
            -DisplayName "MiDesk Relay" -Description "Relay de emparejamiento de MiDesk (TCP $port)." | Out-Null

# Si el proceso muere, Windows reinicia el servicio
& sc.exe failure $svc reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

# Firewall: permitir el ejecutable nuevo (las reglas antiguas apuntan a bin\Debug)
$ruleName = "MiDesk Relay (servicio)"
Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Program $exe -Action Allow -Profile Any | Out-Null
Write-Host "Regla de firewall creada para $exe"

$created = Get-Service -Name $svc -ErrorAction SilentlyContinue
if (-not $created) { throw "El servicio no se creó. Revisa el nombre y los permisos." }
Write-Host "Servicio creado. Arrancando..."

Start-Service -Name $svc
Start-Sleep -Seconds 4

Get-Service -Name $svc | Format-List Name, DisplayName, Status, StartType

$tcp = Test-NetConnection -ComputerName 127.0.0.1 -Port $port -InformationLevel Quiet -WarningAction SilentlyContinue
Write-Host ("Puerto {0} escuchando: {1}" -f $port, $tcp)

$log = Join-Path $env:ProgramData 'MiDeskRelay\relay.log'
if (Test-Path $log) {
    Write-Host "--- últimas líneas del log ---"
    Get-Content $log -Tail 6
}

Write-Host ""
Write-Host "Listo. El relay arrancará solo al iniciar Windows."
Read-Host "Pulsa Intro para cerrar"
