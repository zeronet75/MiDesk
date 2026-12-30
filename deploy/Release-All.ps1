# Publica una versión nueva de MiDesk en todas las plataformas:
# sube la versión, compila Windows (instalador + portable), Linux y Android,
# despliega en los equipos disponibles y crea la release en GitHub.
#
#   .\Release-All.ps1                    # sube el patch (1.0.4 -> 1.0.5) y hace todo
#   .\Release-All.ps1 -Version 1.1.0      # versión concreta
#   .\Release-All.ps1 -Bump minor         # 1.0.4 -> 1.1.0
#   .\Release-All.ps1 -SkipDeploy         # solo compila y publica la release
#   .\Release-All.ps1 -SkipRelease        # compila y despliega, sin tocar GitHub
#   .\Release-All.ps1 -SkipAndroid -SkipLinux
#
# Requisitos: Inno Setup, gh autenticado, SSH a los equipos y adb si hay móvil.

param(
    [string]$Version,
    [ValidateSet('none', 'patch', 'minor', 'major')][string]$Bump = 'patch',
    [switch]$SkipWindows,
    [switch]$SkipLinux,
    [switch]$SkipAndroid,
    [switch]$SkipDeploy,
    [switch]$SkipLocal,
    [switch]$SkipRelease,
    [string]$WindowsLaptop = '',
    [string]$Zorin = 'portatil',
    [string]$Key = "$env:USERPROFILE\.ssh\id_ed25519"
)

$ErrorActionPreference = 'Stop'
# git log sale en UTF-8: sin esto las notas del release salían con acentos rotos.
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$root = Split-Path $PSScriptRoot -Parent
$windowsProj = Join-Path $root 'MiDesk\MiDesk.csproj'
$linuxProj = Join-Path $root 'MiDesk.Linux\MiDesk.Linux.csproj'
$androidProj = Join-Path $root 'MiDesk.Android\MiDesk.Android.csproj'

function Get-CurrentVersion {
    $m = Select-String -Path $windowsProj -Pattern '<Version>([\d.]+)</Version>'
    return [version]$m.Matches[0].Groups[1].Value
}

function Set-ProjectVersion([version]$v) {
    $text = $v.ToString(3)
    foreach ($proj in @($windowsProj, $linuxProj)) {
        $c = Get-Content $proj -Raw
        $c = $c -replace '<Version>[\d.]+</Version>', "<Version>$text</Version>"
        Set-Content -Path $proj -Value $c -NoNewline
    }
    # Android: versionCode entero que debe crecer en cada publicación.
    $c = Get-Content $androidProj -Raw
    $code = [int][regex]::Match($c, '<ApplicationVersion>(\d+)</ApplicationVersion>').Groups[1].Value
    $c = $c -replace '<ApplicationVersion>\d+</ApplicationVersion>', "<ApplicationVersion>$($code + 1)</ApplicationVersion>"
    $c = $c -replace '<ApplicationDisplayVersion>[\d.]+</ApplicationDisplayVersion>', "<ApplicationDisplayVersion>$text</ApplicationDisplayVersion>"
    Set-Content -Path $androidProj -Value $c -NoNewline
}

function Step($name) { Write-Host "`n=== $name ===" -ForegroundColor Cyan }

# ---------- Versión ----------
$current = Get-CurrentVersion
if (-not $Version) {
    $next = switch ($Bump) {
        'patch' { "$($current.Major).$($current.Minor).$($current.Build + 1)" }
        'minor' { "$($current.Major).$($current.Minor + 1).0" }
        'major' { "$($current.Major + 1).0.0" }
        default { $current.ToString(3) }
    }
    $Version = $next
}
$prev = $current.ToString(3)
Step "Versión $prev -> $Version"
Set-ProjectVersion ([version]$Version)

# ---------- Compilación ----------
if (-not $SkipWindows) {
    Step 'Windows: instalador y portable'
    & (Join-Path $PSScriptRoot 'windows\Build-Installer.ps1') -Version $Version
    & (Join-Path $PSScriptRoot 'windows\Build-Portable.ps1') -Version $Version
}

$linuxTar = Join-Path $root 'publish\linux-x64.tar.gz'
$debOut = $null
if (-not $SkipLinux) {
    Step 'Linux: publicación'
    $linuxOut = Join-Path $root 'publish\linux-x64'
    if (Test-Path $linuxOut) { Remove-Item $linuxOut -Recurse -Force }
    dotnet publish (Join-Path $root 'MiDesk.Linux\MiDesk.Linux.csproj') -c Release -r linux-x64 --self-contained true -o $linuxOut --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish Linux falló' }
    if (Test-Path $linuxTar) { Remove-Item $linuxTar -Force }
    tar -czf $linuxTar -C $linuxOut .

    # El actualizador de Linux busca un asset .deb: se construye con dpkg-deb en WSL.
    $debOut = Join-Path $root "publish\midesk-linux_${Version}_amd64.deb"
    if (Test-Path $debOut) { Remove-Item $debOut -Force }
    if (Get-Command wsl -ErrorAction SilentlyContinue) {
        $toWsl = { param($p) '/mnt/' + $p.Substring(0,1).ToLower() + ($p.Substring(2) -replace '\\','/') }
        $wslScript = & $toWsl (Join-Path $PSScriptRoot 'linux\build-deb.sh')
        $wslSource = & $toWsl $linuxOut
        $wslTarget = & $toWsl $debOut
        wsl -d Ubuntu -e bash -lc "bash '$wslScript' '$wslSource' '$wslTarget'"
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $debOut)) {
            Write-Warning 'No se pudo construir el .deb en WSL.'
            $debOut = $null
        }
    } else {
        Write-Warning 'WSL no disponible: no se construye el .deb.'
        $debOut = $null
    }
}

# El APK de Release es el que se publica y se instala en el móvil.
$apk = Join-Path $root 'MiDesk.Android\bin\Release\net11.0-android\com.zerotools.midesk-Signed.apk'
if (-not $SkipAndroid) {
    Step 'Android: APK'
    dotnet build (Join-Path $root 'MiDesk.Android\MiDesk.Android.csproj') -c Release -nologo -v q `
        -p:EmbedAssembliesIntoApk=true -p:AndroidSdkDirectory="$env:LOCALAPPDATA\Android\Sdk"
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build Android falló' }
    if (-not (Test-Path $apk)) { throw 'No se generó el APK de Release.' }
}

# ---------- Despliegue ----------
if (-not $SkipDeploy) {
    $deployFailures = @()
    if (-not $SkipLocal) {
        Step 'Despliegue en este PC (MiDesk instalado)'
        $installed = 'C:\Program Files\MiDesk\MiDesk.exe'
        if (Test-Path $installed) {
            $localLog = Join-Path $env:TEMP 'local-update.log'
            $localScript = Join-Path $env:TEMP 'deploy-local.ps1'
            @"
`$log = '$localLog'
function L(`$m) { Add-Content `$log "`$(Get-Date -f 'HH:mm:ss') `$m" }
try {
  Get-Process MiDesk -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep -Seconds 2
  robocopy '$root\publish\win-x64' 'C:\Program Files\MiDesk' /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
  if (`$LASTEXITCODE -ge 8) { throw "robocopy fallo (exit=`$LASTEXITCODE)" }
  L "Version: `$((Get-Item 'C:\Program Files\MiDesk\MiDesk.exe').VersionInfo.ProductVersion)"
  L 'OK'
} catch { L "ERROR: `$(`$_.Exception.Message)" }
"@ | Set-Content $localScript -Encoding UTF8
            Remove-Item $localLog -ErrorAction SilentlyContinue
            Start-Process pwsh -Verb RunAs -Wait -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $localScript
            if (-not (Select-String -Path $localLog -Pattern 'OK' -Quiet -ErrorAction SilentlyContinue)) {
                $deployFailures += 'Este PC: la actualización local no se completó'
            }
            Start-Process 'C:\Program Files\MiDesk\MiDesk.exe'
        }
    }
    if (-not $SkipWindows -and $WindowsLaptop) {
        Step "Despliegue Windows en $WindowsLaptop"
        $zip = Join-Path $env:TEMP 'midesk-update.zip'
        if (Test-Path $zip) { Remove-Item $zip -Force }
        Compress-Archive -Path (Join-Path $root 'publish\win-x64\*') -DestinationPath $zip
        scp -i $Key -o BatchMode=yes $zip "${WindowsLaptop}:midesk-update.zip"
        if ($LASTEXITCODE -ne 0) { $deployFailures += "Windows ($WindowsLaptop): no se pudo copiar el paquete (¿apagado?)" }
        else {
            ssh -i $Key -o BatchMode=yes $WindowsLaptop 'schtasks /run /tn midesk_update' |
                Where-Object { $_ -match 'CORRECTO|Correcto' }
            if ($LASTEXITCODE -ne 0) { $deployFailures += "Windows ($WindowsLaptop): no se pudo lanzar la actualización" }
        }
    }
    if (-not $SkipLinux) {
        Step "Despliegue Linux en $Zorin"
        scp -i $Key -o BatchMode=yes $linuxTar "${Zorin}:/tmp/linux-x64.tar.gz"
        if ($LASTEXITCODE -ne 0) { $deployFailures += "Linux ($Zorin): no se pudo copiar el paquete" }
        else {
            $remote = 'cd /tmp && rm -rf midesk-deploy && mkdir midesk-deploy && tar xzf linux-x64.tar.gz -C midesk-deploy && ' +
                'rm -f /opt/midesk-linux/MiDesk.Linux && cp -a midesk-deploy/. /opt/midesk-linux/ && ' +
                'chmod +x /opt/midesk-linux/MiDesk.Linux && rm -rf midesk-deploy linux-x64.tar.gz && echo DESPLEGADO'
            ssh -i $Key -o BatchMode=yes $Zorin $remote
            if ($LASTEXITCODE -ne 0) { $deployFailures += "Linux ($Zorin): falló la actualización" }
        }
    }
    if (-not $SkipAndroid) {
        Step 'Despliegue Android (si hay móvil conectado)'
        $adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
        # -PassThru + WaitForExit con plazo: -Wait espera también al demonio de adb,
        # que nunca termina y deja el script colgado (pasó con la 1.0.14).
        $devicesFile = Join-Path $env:TEMP 'adb-devices.txt'
        $proc = Start-Process $adb -ArgumentList 'devices' -NoNewWindow -PassThru -RedirectStandardOutput $devicesFile
        if (-not $proc.WaitForExit(15000)) { try { $proc.Kill() } catch { } }
        if ((Get-Content $devicesFile -Raw -ErrorAction SilentlyContinue) -match '\tdevice') {
            & $adb install -r $apk
            if ($LASTEXITCODE -ne 0) { $deployFailures += 'Android: la instalación no se completó (acepta el aviso en el móvil)' }
        }
        else { Write-Host 'Sin móvil conectado: se salta.' }
        # El demonio adb hereda la salida del script y deja la tubería abierta:
        # se cierra SIEMPRE (también sin móvil) para que el proceso no quede esperando.
        & $adb kill-server
    }
    if ($deployFailures.Count -gt 0) {
        Write-Warning ("Despliegues pendientes:`n - " + ($deployFailures -join "`n - "))
    }
}

# ---------- Repositorio y release ----------
Step 'Git: commit y push de la versión'
Push-Location $root
try {
    git add $windowsProj $linuxProj $androidProj
    git commit -m "Subir la version a $Version"
    if ($LASTEXITCODE -ne 0) { throw 'git commit falló' }
    git push origin main
    if ($LASTEXITCODE -ne 0) { throw 'git push falló: no se publica la release sobre un main desactualizado' }
}
finally { Pop-Location }

if (-not $SkipRelease) {
    Step "Release v$Version en GitHub"
    $assets = @()
    if (-not $SkipWindows) {
        $assets += Join-Path $root "publish\installer\MiDesk-$Version-win-x64-setup.exe"
        $assets += Join-Path $root "publish\portable\MiDesk-$Version-win-x64-portable.zip"
    }
    if (-not $SkipLinux -and (Test-Path $linuxTar)) {
        $assets += $linuxTar
        if ($debOut -and (Test-Path $debOut)) { $assets += $debOut }
    }
    if (-not $SkipAndroid -and (Test-Path $apk)) {
        $assets += $apk
    }
    # Firma SHA-256 junto a cada asset, por si la API no publica el digest.
    foreach ($file in @($assets)) {
        $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $(Split-Path $file -Leaf)" | Set-Content "$file.sha256" -Encoding ASCII
        $assets += "$file.sha256"
    }
    $notesFile = Join-Path $env:TEMP "midesk-$Version-notes.md"
    git -C $root fetch --tags --force 2>$null | Out-Null
    $prevTag = (git -C $root describe --tags --abbrev=0 2>$null)
    $range = if ($prevTag) { "$prevTag..HEAD" } else { 'HEAD' }
    # La cabecera nombra la versión del tag anterior (puede haber varias versiones
    # de proyecto sin release, como pasó entre la 1.0.31 y la 1.0.33).
    $prevName = if ($prevTag) { $prevTag.TrimStart('v') } else { $prev }
    $changes = (git -C $root log $range --pretty=format:'- %s' --reverse |
        Where-Object { $_ -notmatch 'Subir la version' }) -join "`n"
    @"
## MiDesk $Version

Cambios desde ${prevName}:

$changes
"@ | Set-Content $notesFile -Encoding UTF8
    gh release create "v$Version" --title "MiDesk $Version" --notes-file $notesFile --target main @assets
    if ($LASTEXITCODE -ne 0) { throw 'gh release create falló' }
}

Step "Listo: MiDesk $Version"
