# Verificación automática de funciones de sesión en el invitado Windows.
# Requisitos: MiDesk abierto con una sesión activa (ventana "MiDesk — <equipo>") y la
# máquina desbloqueada. Ejecutar en el equipo invitado (PowerShell de 64 bits).
# Uso: powershell -NoProfile -ExecutionPolicy Bypass -File verify-windows-session.ps1
param(
    [string]$ProcessName = "MiDesk",
    [string]$TestFile = ""
)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

public static class MiDeskDropQA
{
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    const uint LEFTDOWN = 0x0002;
    const uint LEFTUP = 0x0004;

    public static void CloseWindowByTitle(uint targetPid, string title)
    {
        var h = FindWindowByTitle(targetPid, title);
        if (h != IntPtr.Zero) PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
    }

    public static IntPtr FindWindowByTitle(uint targetPid, string title)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) =>
        {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == targetPid && IsWindowVisible(h))
            {
                var sb = new System.Text.StringBuilder(512);
                GetWindowText(h, sb, 512);
                if (sb.ToString() == title) { found = h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string DragDropFile(string file, int targetX, int targetY)
    {
        string result = "timeout";
        var thread = new Thread(() =>
        {
            try
            {
                var data = new DataObject();
                var col = new System.Collections.Specialized.StringCollection();
                col.Add(file);
                data.SetFileDropList(col);
                var form = new Form
                {
                    Text = "MiDeskDropQA", Width = 180, Height = 90,
                    StartPosition = FormStartPosition.Manual, Left = 40, Top = 40,
                    TopMost = true, ShowInTaskbar = false
                };
                form.MouseDown += (s, e) =>
                {
                    try { result = "effect=" + form.DoDragDrop(data, DragDropEffects.Copy); }
                    catch (Exception ex) { result = "dragErr=" + ex.Message; }
                    try { form.Close(); } catch { }
                };
                form.Shown += (s, e) =>
                {
                    try { form.Activate(); form.BringToFront(); } catch { }
                    var mover = new Thread(() =>
                    {
                        Thread.Sleep(1100);
                        int sx = form.Left + form.Width / 2;
                        int sy = form.Top + form.Height / 2;
                        SetCursorPos(sx, sy);
                        Thread.Sleep(300);
                        mouse_event(LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                        Thread.Sleep(600);
                        for (int i = 1; i <= 24; i++)
                        {
                            SetCursorPos(sx + (targetX - sx) * i / 24, sy + (targetY - sy) * i / 24);
                            Thread.Sleep(45);
                        }
                        Thread.Sleep(500);
                        mouse_event(LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    });
                    mover.IsBackground = true;
                    mover.Start();
                    var guard = new Thread(() =>
                    {
                        Thread.Sleep(12000);
                        try { if (!form.IsDisposed) form.BeginInvoke(new Action(() => form.Close())); } catch { }
                    });
                    guard.IsBackground = true;
                    guard.Start();
                };
                Application.Run(form);
            }
            catch (Exception ex) { result = "outerErr=" + ex.Message; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(16000);
        return result;
    }
}
"@

function Find-MenuItem($root, $cond, $pattern) {
    foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) {
        $found = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
            Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::MenuItem -and $_.Current.Name -like $pattern } |
            Select-Object -First 1
        if ($found) { return $found }
    }
    return $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond) |
        Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::MenuItem -and $_.Current.Name -like $pattern } |
        Select-Object -First 1
}

function Invoke-SessionButton($sess, $pattern) {
    $all = $sess.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $btn = $all | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -and $_.Current.Name -like $pattern } | Select-Object -First 1
    if (-not $btn) { throw "botón no encontrado: $pattern" }
    $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

$results = @()
$failed = 0
function Record([string]$name, [bool]$ok, [string]$detail) {
    $script:results += ('{0}: {1} - {2}' -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $name, $detail)
    if (-not $ok) { $script:failed++ }
}

try {
    $proc = Get-Process $ProcessName -ErrorAction Stop | Select-Object -First 1
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
    $sess = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond) |
        Where-Object { $_.Current.Name -like "$ProcessName *" -and $_.Current.Name -ne $ProcessName } | Select-Object -First 1
    if (-not $sess) { throw "no hay ventana de sesión activa de $ProcessName" }
    if (-not $TestFile) {
        $TestFile = Join-Path $env:TEMP 'midesk-qa-transfer.bin'
        if (-not (Test-Path $TestFile)) { [IO.File]::WriteAllBytes($TestFile, (New-Object byte[] 2097152)) }
    }
    if (-not (Test-Path $TestFile)) { throw "no existe el archivo de prueba: $TestFile" }
    $hwnd = [IntPtr]$sess.Current.NativeWindowHandle
    [MiDeskDropQA]::SetForegroundWindow($hwnd) | Out-Null

    # 1) Pegar imagen del portapapeles con Ctrl+V
    try {
        $before = @(Get-ChildItem (Join-Path $env:TEMP 'MiDesk') -Filter 'portapapeles_*.png' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
        $bmp = New-Object System.Drawing.Bitmap 320, 200
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::FromArgb(220, 40, 160))
        $g.FillEllipse([System.Drawing.Brushes]::Yellow, 80, 40, 160, 120)
        $g.Dispose()
        [System.Windows.Forms.Clipboard]::SetImage($bmp)
        Start-Sleep -Milliseconds 500
        [MiDeskDropQA]::SetForegroundWindow($hwnd) | Out-Null
        Start-Sleep -Milliseconds 300
        [System.Windows.Forms.SendKeys]::SendWait('^v')
        Start-Sleep -Seconds 2
        $after = @(Get-ChildItem (Join-Path $env:TEMP 'MiDesk') -Filter 'portapapeles_*.png' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
        $new = @($after | Where-Object { $before -notcontains $_ })
        Record 'pegar imagen' ($new.Count -gt 0) (($new | Select-Object -First 1) -join ', ')
    } catch { Record 'pegar imagen' $false $_.Exception.Message }

    # 2) Buscador del menú Acciones
    try {
        Invoke-SessionButton $sess 'Acciones*'
        Start-Sleep -Milliseconds 700
        $searchItem = Find-MenuItem $root $cond '*Buscar en Acciones*'
        if (-not $searchItem) { throw 'no aparece Buscar en Acciones...' }
        $searchItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $h = [IntPtr]::Zero
        for ($i = 0; $i -lt 30 -and $h -eq [IntPtr]::Zero; $i++) {
            Start-Sleep -Milliseconds 150
            $h = [MiDeskDropQA]::FindWindowByTitle([uint32]$proc.Id, 'Buscar en Acciones')
        }
        if ($h -eq [IntPtr]::Zero) { throw 'no se abrió el diálogo de búsqueda' }
        $prompt = [System.Windows.Automation.AutomationElement]::FromHandle($h)
        $pall = $prompt.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        $edit = $pall | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Edit } | Select-Object -First 1
        $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('archivo')
        $ok = $pall | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -and $_.Current.Name -eq 'Aceptar' } | Select-Object -First 1
        $ok.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 900
        $menuItems = @()
        foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) {
            $menuItems += $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
                Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::MenuItem -and $_.Current.Name } |
                ForEach-Object { $_.Current.Name }
        }
        $menuItems = @($menuItems | Select-Object -Unique)
        $allMatch = ($menuItems.Count -gt 0) -and (@($menuItems | Where-Object { $_ -notmatch 'archivo' }).Count -eq 0)
        Record 'buscador Acciones' $allMatch ("$($menuItems.Count) items: " + ($menuItems -join ' | '))
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
    } catch {
        Record 'buscador Acciones' $false $_.Exception.Message
        try { [MiDeskDropQA]::CloseWindowByTitle([uint32]$proc.Id, 'Buscar en Acciones') } catch { }
        try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
    }

    # 3) Calidad adaptativa en ejecución
    try {
        [MiDeskDropQA]::SetForegroundWindow($hwnd) | Out-Null
        Invoke-SessionButton $sess 'Calidad*'
        Start-Sleep -Milliseconds 700
        $adapt = Find-MenuItem $root $cond '*Adaptativo*'
        if (-not $adapt) { throw 'no aparece Adaptativo' }
        $adapt.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 7
        $log = Join-Path $env:APPDATA 'MiDesk\midesk.log'
        $hits = @(Get-Content $log -Tail 60 -ErrorAction SilentlyContinue | Where-Object { $_ -like '*Calidad adaptativa*' })
        Record 'calidad adaptativa' ($hits.Count -gt 0) (($hits | Select-Object -Last 1) -join '')
        Invoke-SessionButton $sess 'Calidad*'
        Start-Sleep -Milliseconds 700
        $bal = Find-MenuItem $root $cond '*Equilibrado*'
        if ($bal) { $bal.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    } catch { Record 'calidad adaptativa' $false $_.Exception.Message }

    # 4) Arrastrar y soltar archivo sobre la sesión
    try {
        [MiDeskDropQA]::SetForegroundWindow($hwnd) | Out-Null
        Start-Sleep -Milliseconds 300
        try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
        Start-Sleep -Milliseconds 600
        [MiDeskDropQA]::SetForegroundWindow($hwnd) | Out-Null
        Start-Sleep -Milliseconds 500
        $r = $sess.Current.BoundingRectangle
        $tx = [int]($r.X + $r.Width * 0.45)
        $ty = [int]($r.Y + $r.Height * 0.50)
        $res = [MiDeskDropQA]::DragDropFile($TestFile, $tx, $ty)
        Start-Sleep -Seconds 2
        Record 'arrastrar y soltar' ($res -eq 'effect=Copy') "target=$tx,$ty $res"
    } catch { Record 'arrastrar y soltar' $false $_.Exception.Message }
} catch {
    Record 'general' $false $_.Exception.Message
}

$out = Join-Path $env:TEMP 'midesk-qa-windows.txt'
$results | Set-Content $out -Encoding UTF8
$results | Write-Output
if ($failed -gt 0) { exit 1 }
