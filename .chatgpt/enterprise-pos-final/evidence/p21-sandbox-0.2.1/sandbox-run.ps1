# Runs INSIDE Windows Sandbox (a clean Windows 11). Scenarios come from C:\Setup\in\scenarios.txt, one token per line:
#   old-0.2.0   install the 0.2.0 server (expected to reproduce the cluster/service failure on a bare machine)
#   new         install the 0.2.1 server on a clean machine
#   rerun       run the 0.2.1 server installer again over the existing installation (fields empty)
#   junk        wipe ProgramData\HotelPOS, leave a half-created cluster (junk + PG_VERSION, no pg_control), install 0.2.1
#   port        wipe, hold TCP 5432 with another listener, install 0.2.1
#   wipe        uninstall the server and delete ProgramData\HotelPOS (between scenarios)
# Passwords are generated here and never written to the log. Results: C:\Setup\out\run-<n>.log, screenshots, copied logs.
$ErrorActionPreference = 'Continue'
$Out = 'C:\Setup\out'; $In = 'C:\Setup\in'
New-Item -ItemType Directory -Force $Out | Out-Null
$log = Join-Path $Out 'run.log'
function Log([string] $m) { "$(Get-Date -Format HH:mm:ss) $m" | Add-Content $log -Encoding UTF8 }
function NewPw { $b = New-Object byte[] 12; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); 'Aa1!' + (([Convert]::ToBase64String($b)) -replace '[^A-Za-z0-9]', 'x') }
$srv = 'C:\Program Files\HotelPOS\Server'
$pgRoot = 'C:\ProgramData\HotelPOS\pg'
$base = 'http://localhost:5000'
$dbPw = NewPw; $adminPw = NewPw
$script:listener = $null

function Wait-Health([int] $secs = 120) {
    for ($i = 0; $i -lt ($secs / 3); $i++) {
        try { $h = Invoke-RestMethod "$base/health" -TimeoutSec 5; return $h.data.status } catch { Start-Sleep 3 }
    }
    return $null
}
function VcState {
    $k = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64' -ErrorAction SilentlyContinue
    if ($k) { "Installed=$($k.Installed) Version=$($k.Version) Bld=$($k.Bld)" } else { 'registry key absent (no VC++ runtime installed)' }
}
function Report([string] $tag) {
    Log "[$tag] VC++: $(VcState)"
    Log "[$tag] services: HotelPOSApi=$((Get-Service HotelPOSApi -ErrorAction SilentlyContinue).Status) HotelPOSDb=$((Get-Service HotelPOSDb -ErrorAction SilentlyContinue).Status)"
    Log "[$tag] pg data: PG_VERSION=$(Test-Path "$pgRoot\data\PG_VERSION") pg_control=$(Test-Path "$pgRoot\data\global\pg_control") junk.txt=$(Test-Path "$pgRoot\data\junk.txt")"
    Log "[$tag] data-dir ACL: $((& icacls "$pgRoot\data" 2>&1 | Select-Object -First 5 | ForEach-Object { "$_".Trim() }) -join ' ; ')"
    Log "[$tag] HotelPOSDb runs as: $((Get-CimInstance Win32_Service -Filter "Name='HotelPOSDb'" -ErrorAction SilentlyContinue).StartName)"
    $conf = Get-Content "$pgRoot\data\postgresql.conf" -ErrorAction SilentlyContinue | Select-String '^\s*port\s*=' | Select-Object -Last 1
    Log "[$tag] postgresql.conf: $conf"
    $cs = (Get-Content "$srv\appsettings.Production.json" -Raw -ErrorAction SilentlyContinue | ConvertFrom-Json -ErrorAction SilentlyContinue).ConnectionStrings.HotelPOS
    Log "[$tag] API connection string: $($cs -replace 'Password=.*$', 'Password=***')"
    Log "[$tag] listeners 5432-5434: $((Get-NetTCPConnection -State Listen -LocalPort 5432,5433,5434 -ErrorAction SilentlyContinue | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort) pid $($_.OwningProcess) $((Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName)" }) -join '; ')"
    $health = Wait-Health 20
    Log "[$tag] health: $health"
    try { $i = Invoke-RestMethod "$base/api/system/info" -TimeoutSec 8; Log "[$tag] system/info apiVersion=$($i.data.apiVersion) minClientVersion=$($i.data.minClientVersion)" } catch { Log "[$tag] system/info failed: $($_.Exception.Message)" }
}
function Save-Logs([string] $tag) {
    Copy-Item "$srv\configure-server.log" "$Out\$tag-configure-server.log" -ErrorAction SilentlyContinue
    Copy-Item "$pgRoot\initdb.log" "$Out\$tag-initdb.log" -ErrorAction SilentlyContinue
    $newest = Get-ChildItem "$pgRoot\data\log" -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($newest) { Copy-Item $newest.FullName "$Out\$tag-pg-log-$($newest.Name)" -ErrorAction SilentlyContinue }
    Get-ChildItem 'C:\Install' -Filter 'setup-*.log' -ErrorAction SilentlyContinue | ForEach-Object { }
}

Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
$script:shot = 0
function Shot([string] $name) {
    try {
        $script:shot++
        $b = [Windows.Forms.SystemInformation]::VirtualScreen
        $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
        [Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
        $bmp.Save("$Out\shot-{0:00}-$name.png" -f $script:shot, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    } catch {}
}
function Get-SetupWindow {
    $root = [Windows.Automation.AutomationElement]::RootElement
    for ($i = 0; $i -lt 60; $i++) {
        foreach ($w in $root.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)) {
            if ($w.Current.Name -like 'Setup - HotelPOS*') { return $w }
        }
        Start-Sleep 1
    }
}
function Get-Visible($win, $type) {
    $cond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    @($win.FindAll([Windows.Automation.TreeScope]::Descendants, $cond) | Where-Object { -not $_.Current.IsOffscreen })
}
function Page-Text($win) { (Get-Visible $win ([Windows.Automation.ControlType]::Text) | ForEach-Object { $_.Current.Name }) -join ' | ' }
function Click-Wizard($win, [string] $prefix) {
    $b = Get-Visible $win ([Windows.Automation.ControlType]::Button) | Where-Object { $_.Current.Name -like "$prefix*" } | Select-Object -First 1
    if (-not $b) { return $false }
    $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 3; return $true
}
function Set-Field($win, [int] $index, [string] $value) {
    $edits = Get-Visible $win ([Windows.Automation.ControlType]::Edit)
    # Focus the FIRST visible edit, then Tab to the wanted one: the lower fields of a tall page are clipped by the small
    # sandbox window and SetFocus on them silently does nothing.
    if ($edits.Count -lt 1) { Log '  no edit visible'; return }
    $edits[0].SetFocus(); Start-Sleep -Milliseconds 500
    for ($t = 0; $t -lt $index; $t++) { [Windows.Forms.SendKeys]::SendWait('{TAB}'); Start-Sleep -Milliseconds 250 }
    [Windows.Forms.SendKeys]::SendWait('^a'); [Windows.Forms.SendKeys]::SendWait($value)
    Start-Sleep -Milliseconds 300
}
# The Inno message box ("Setup") that shows the failure reason: returns its text and clicks OK.
function Get-ErrorBox {
    $root = [Windows.Automation.AutomationElement]::RootElement
    foreach ($w in $root.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)) {
        if ($w.Current.Name -eq 'Setup') { return $w }
    }
}
function Run-Wizard([string] $installer, [string] $label, [string] $dbPassword, [string] $adminPassword) {
    $proc = Start-Process $installer -ArgumentList "/LOG=$Out\setup-$label.log" -PassThru
    $win = Get-SetupWindow
    if (-not $win) { Log "${label}: the wizard window did not appear"; return $false }
    Start-Sleep 2; Shot "$label-start"
    $installed = $false
    # Fixed page order (the wizard's labels are not exposed as UIA Text): destination, PostgreSQL choice, Database,
    # Administrator, HTTPS certificate, Ready. On an upgrade the password fields stay empty.
    $null = Click-Wizard $win 'Next'
    $null = Click-Wizard $win 'Next'
    Shot "$label-database-page"
    if ($dbPassword) { Set-Field $win 4 $dbPassword }
    Shot "$label-database-filled"
    $null = Click-Wizard $win 'Next'
    if ($adminPassword) { Set-Field $win 0 $adminPassword; Set-Field $win 1 $adminPassword }
    Shot "$label-admin-page"
    $null = Click-Wizard $win 'Next'
    $null = Click-Wizard $win 'Next'
    Shot "$label-ready-page"
    $installed = Click-Wizard $win 'Install'
    $deadline = (Get-Date).AddMinutes(12); $outcome = 'timeout'
    while ((Get-Date) -lt $deadline) {
        Start-Sleep 4
        $fin = Get-Visible $win ([Windows.Automation.ControlType]::Button) | Where-Object { $_.Current.Name -like 'Finish*' }
        if ($fin) { $outcome = 'finished'; break }
        $box = Get-ErrorBox
        if ($box) {
            $texts = (Get-Visible $box ([Windows.Automation.ControlType]::Text) | ForEach-Object { $_.Current.Name }) -join ' // '
            Shot "$label-errorbox"
            Log "$label ERROR BOX: $texts"
            $ok = Get-Visible $box ([Windows.Automation.ControlType]::Button) | Where-Object { $_.Current.Name -like 'OK*' } | Select-Object -First 1
            if ($ok) { $ok.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 3 }
            $outcome = 'error-box'
            # continue: the installer then shows its Finish page
        }
        if ($proc.HasExited) { if ($outcome -eq 'timeout') { $outcome = 'exited' }; break }
    }
    Shot "$label-end"
    $fin = Get-Visible $win ([Windows.Automation.ControlType]::Button) | Where-Object { $_.Current.Name -like 'Finish*' }
    if ($fin) { $null = Click-Wizard $win 'Finish' }
    $null = $proc.WaitForExit(90000)
    Log "$label wizard outcome: $outcome; installer exit code $(if ($proc.HasExited) { $proc.ExitCode } else { 'still running' })"
    Save-Logs $label
    return ($outcome -eq 'finished')
}
function Wipe {
    Log 'WIPE: uninstalling HotelPOS Server and deleting ProgramData\HotelPOS'
    $un = Get-ChildItem $srv -Filter 'unins*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($un) { Start-Process $un.FullName -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait }
    foreach ($s in 'HotelPOSApi', 'HotelPOSDb') { & sc.exe stop $s 2>&1 | Out-Null }
    Start-Sleep 5
    Get-Process postgres, HotelPOS.Api -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    foreach ($s in 'HotelPOSApi', 'HotelPOSDb') { & sc.exe delete $s 2>&1 | Out-Null }
    Start-Sleep 3
    Remove-Item 'C:\ProgramData\HotelPOS' -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $srv -Recurse -Force -ErrorAction SilentlyContinue
    Log "WIPE done: ProgramData\HotelPOS exists=$(Test-Path 'C:\ProgramData\HotelPOS'); server dir exists=$(Test-Path $srv)"
}
function Hold-Port5432 {
    $script:listener = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-Command', '$l=New-Object Net.Sockets.TcpListener([Net.IPAddress]::Any,5432);$l.Start();Start-Sleep 7200'
    Start-Sleep 4
    Log "port 5432 held by pid $($script:listener.Id): $((Get-NetTCPConnection -State Listen -LocalPort 5432 -ErrorAction SilentlyContinue | ForEach-Object { "$($_.LocalAddress)" }) -join ',')"
}

Log "START OS: $((Get-CimInstance Win32_OperatingSystem).Caption) $((Get-CimInstance Win32_OperatingSystem).Version)"
Log "Clean-machine facts: VC++ $(VcState); PostgreSQL folder: $(Test-Path 'C:\Program Files\PostgreSQL'); vcruntime140.dll in System32: $(Test-Path "$env:SystemRoot\System32\vcruntime140.dll"); msvcp140.dll: $(Test-Path "$env:SystemRoot\System32\msvcp140.dll")"
Log "Power: $(try { $ps = [Windows.Forms.SystemInformation]::PowerStatus; "line=$($ps.PowerLineStatus) battery=$($ps.BatteryChargeStatus)" } catch { 'unknown' }); Win32_Battery present: $([bool](Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue))"
New-Item -ItemType Directory -Force C:\Install | Out-Null
Copy-Item "$In\*.exe" C:\Install -Force

# Background watcher (watcher.ps1): presses OK on Inno's message boxes, which otherwise block the wizard's UI thread and every UIA call here.
Start-Process powershell.exe -WindowStyle Hidden -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','C:\Setup\in\watcher.ps1'

$n = 0
foreach ($sc in (Get-Content "$In\scenarios.txt" | Where-Object { $_.Trim() })) {
    $sc = $sc.Trim(); $n++
    Log "=== scenario $n : $sc ==="
    switch ($sc) {
        'old-0.2.0' { $null = Run-Wizard 'C:\Install\HotelPOS-Server-Setup-0.2.0.exe' "s$n-old020" $dbPw $adminPw; Report "s$n-old020" }
        'new'       { $null = Run-Wizard 'C:\Install\HotelPOS-Server-Setup-0.2.1.exe' "s$n-new" $dbPw $adminPw; Report "s$n-new" }
        'rerun'     { $null = Run-Wizard 'C:\Install\HotelPOS-Server-Setup-0.2.1.exe' "s$n-rerun" '' ''; Report "s$n-rerun" }
        'junk' {
            Wipe
            New-Item -ItemType Directory -Force "$pgRoot\data\base" | Out-Null
            Set-Content "$pgRoot\data\junk.txt" 'leftover of a failed attempt'
            Set-Content "$pgRoot\data\PG_VERSION" '18'
            Log "junk prepared: $((Get-ChildItem "$pgRoot\data" -Force | ForEach-Object Name) -join ', ')"
            $null = Run-Wizard 'C:\Install\HotelPOS-Server-Setup-0.2.1.exe' "s$n-junk" $dbPw $adminPw; Report "s$n-junk"
        }
        'port' {
            Wipe
            Hold-Port5432
            $null = Run-Wizard 'C:\Install\HotelPOS-Server-Setup-0.2.1.exe' "s$n-port" $dbPw $adminPw; Report "s$n-port"
            if ($script:listener) { Stop-Process -Id $script:listener.Id -Force -ErrorAction SilentlyContinue }
        }
        'wipe' { Wipe }
        'direct' {
            # The Task Scheduler fallback: HOTELPOS_INITDB_DIRECT=1 makes configure-server.ps1 skip the task and run initdb itself.
            Wipe
            $env:HOTELPOS_INITDB_DIRECT = '1'
            $null = Run-Wizard 'C:\Install\HotelPOS-Server-Setup-0.2.1.exe' "s$n-direct" $dbPw $adminPw; Report "s$n-direct"
            Remove-Item Env:\HOTELPOS_INITDB_DIRECT -ErrorAction SilentlyContinue
        }
        'dbg' {
            # Debug the installed (possibly failed) configuration with the patched script from C:\Setup\in: remove only our own
            # test cluster, then run it directly and keep its whole output.
            foreach ($s in 'HotelPOSApi', 'HotelPOSDb') { & sc.exe stop $s 2>&1 | Out-Null }
            Start-Sleep 4
            Get-Process postgres -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            & sc.exe delete HotelPOSDb 2>&1 | Out-Null
            Start-Sleep 3
            Remove-Item $pgRoot -Recurse -Force -ErrorAction SilentlyContinue
            Copy-Item "$In\configure-server.ps1" "$srv\scripts\configure-server.ps1" -Force
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$srv\scripts\configure-server.ps1" -BundledPostgres -DbPassword $dbPw -AdminPassword $adminPw *> "$Out\dbg-s$n.log"
            Log "dbg script exit code $LASTEXITCODE"
            Save-Logs "s$n-dbg"; Report "s$n-dbg"
        }
    }
}
Log 'ALL SCENARIOS DONE'
