# Actualiza la copia instalada de MiDesk en este PC.
# Lo ejecuta la tarea programada «midesk_local_update» con privilegios elevados,
# así que no hace falta aceptar UAC cada vez.
#
#   .\Local-Update.ps1 -Source "D:\Proyecto test\publish\win-x64" -Log C:\Windows\Temp\local-update.log

param(
    [Parameter(Mandatory)][string]$Source,
    [string]$Log = 'C:\Windows\Temp\local-update.log',
    [string]$Destination = 'C:\Program Files\MiDesk'
)

function L($m) { Add-Content $Log "$(Get-Date -f 'HH:mm:ss') $m" }
L 'Inicio'
try {
    Get-Process MiDesk -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
    robocopy $Source $Destination /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    L "robocopy exit=$LASTEXITCODE"
    if ($LASTEXITCODE -ge 8) { throw "robocopy falló (exit=$LASTEXITCODE)" }
    L "Version: $((Get-Item (Join-Path $Destination 'MiDesk.exe')).VersionInfo.ProductVersion)"
    L 'OK'
}
catch { L "ERROR: $($_.Exception.Message)" }
L 'Fin'
