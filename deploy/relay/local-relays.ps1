# Actualiza los relays locales (este PC en el 7080 y Zorin en el 7081).
#
#   .\local-relays.ps1                 # compila y despliega en los dos
#   .\local-relays.ps1 -SkipPc          # solo Zorin
#   .\local-relays.ps1 -SkipZorin       # solo este PC
#
# En este PC la sustitución pide UAC (el servicio MiDeskRelay corre como sistema).
# En Zorin usa sudo: la contraseña se pide aquí y viaja por stdin, nunca como argumento.

param(
    [switch]$SkipPc,
    [switch]$SkipZorin,
    [string]$Zorin = 'portatil',
    [string]$Key = "$env:USERPROFILE\.ssh\id_ed25519"
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent | Split-Path -Parent

function Build([string]$rid) {
    $out = Join-Path $root "publish\relay-$rid"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    Write-Host "Compilando MiDesk.Relay ($rid)…"
    dotnet publish (Join-Path $root 'MiDesk.Relay\MiDesk.Relay.csproj') -c Release -r $rid `
        --self-contained true -o $out --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $rid falló" }
    return $out
}

if (-not $SkipPc) {
    $src = Build 'win-x64'
    $log = Join-Path $env:TEMP 'relay-deploy.log'
    $script = Join-Path $env:TEMP 'deploy-relay.ps1'
    @"
`$log = '$log'
function L(`$m) { Add-Content `$log "`$(Get-Date -f 'HH:mm:ss') `$m" }
L 'Inicio'
`$dest = 'C:\Program Files\MiDeskRelay'
`$backup = "C:\ProgramData\MiDeskRelay-backup-`$(Get-Date -f 'yyyyMMdd-HHmmss')"
try {
  Stop-Service MiDeskRelay -Force -ErrorAction Stop
  New-Item -ItemType Directory -Path `$backup -Force | Out-Null
  Copy-Item "`$dest\*" `$backup -Recurse -Force
  L "Copia de seguridad en `$backup"
  robocopy '$src' `$dest /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
  if (`$LASTEXITCODE -ge 8) { throw "robocopy fallo (exit=`$LASTEXITCODE)" }
  L "robocopy exit=`$LASTEXITCODE"
  Start-Service MiDeskRelay -ErrorAction Stop
  Start-Sleep -Seconds 3
  L "Servicio: `$((Get-Service MiDeskRelay).Status)"
  L "Escuchando 7080: `$((Get-NetTCPConnection -LocalPort 7080 -State Listen -ErrorAction SilentlyContinue).Count -gt 0)"
  L 'OK'
} catch { L "ERROR: `$(`$_.Exception.Message)"; try { Start-Service MiDeskRelay } catch { } }
L 'Fin'
"@ | Set-Content $script -Encoding UTF8
    if (Test-Path $log) { Remove-Item $log -Force }
    Write-Host 'Pidiendo UAC para actualizar el relay de este PC…'
    Start-Process pwsh -Verb RunAs -Wait -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script
    Get-Content $log -ErrorAction SilentlyContinue
}

if (-not $SkipZorin) {
    $src = Build 'linux-x64'
    $tar = Join-Path $root 'publish\relay-linux-x64.tar.gz'
    if (Test-Path $tar) { Remove-Item $tar -Force }
    tar -czf $tar -C $src .
    $pass = Read-Host -AsSecureString 'Contrasena de sudo en Zorin'
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($pass)
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    try {
        scp -i $Key -o BatchMode=yes $tar "${Zorin}:/tmp/relay-linux-x64.tar.gz"
        $remote = 'rm -rf /tmp/relay-deploy && mkdir /tmp/relay-deploy && ' +
            'tar xzf /tmp/relay-linux-x64.tar.gz -C /tmp/relay-deploy && ' +
            'sudo -S -p "" sh -c "systemctl stop midesk-relay && ' +
            'cp -a /opt/midesk/MiDesk.Relay /opt/midesk/MiDesk.Relay.bak && ' +
            'cp -a /opt/midesk/MiDesk.Relay.dll /opt/midesk/MiDesk.Relay.dll.bak && ' +
            'cp -a /tmp/relay-deploy/. /opt/midesk/ && chown -R midesk:midesk /opt/midesk && ' +
            'chmod +x /opt/midesk/MiDesk.Relay && systemctl start midesk-relay" && echo DESPLEGADO'
        $plain | ssh -i $Key -o BatchMode=yes $Zorin $remote
        ssh -i $Key -o BatchMode=yes $Zorin 'systemctl is-active midesk-relay; ss -ltnp 2>/dev/null | grep 7081'
    }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr); $plain = $null }
}
