<#
.SYNOPSIS
    Configures an installed HotelPOS server: production settings, data folders, Windows Service, firewall, start.

.DESCRIPTION
    Run by the server installer (elevated) and safe to run again by hand, e.g. after changing the database
    password. On a re-run the JWT signing key is kept (users stay signed in) and values not given are kept.

    Secrets: the settings file is readable by Administrators and SYSTEM (the service account) only. The installer
    hands over passwords in a temporary JSON file (-SettingsFile), which this script deletes after reading.

.EXAMPLE
    .\configure-server.ps1 -DbPassword 'S3cret!' -AdminPassword 'Admin@2026'
.EXAMPLE
    # Settings only, no service or firewall (for a trial run of the published folder).
    .\configure-server.ps1 -SettingsFile .\install.json -ConfigOnly
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Split-Path -Parent $PSScriptRoot),
    [string] $SettingsFile,
    [string] $DbHost = 'localhost',
    [int] $DbPort = 5432,
    [string] $Database = 'hotelpos',
    [string] $DbUser = 'hotelpos',
    [string] $DbPassword,
    # Optional: with the postgres superuser password the role and database are created when missing (new-database.ps1).
    [string] $SuperuserPassword,
    [string] $AdminPassword,
    [int] $Port = 5000,
    [int] $HttpsPort = 5001,
    # Optional .pfx for the HTTPS endpoint; without one a LAN root CA + server certificate is created (new-lan-certificate.ps1).
    [string] $CertificatePath,
    [string] $CertificatePassword,
    [string] $DataRoot = 'C:\ProgramData\HotelPOS',
    [string] $ServiceName = 'HotelPOSApi',
    [switch] $ConfigOnly,
    # Phase 26: PostgreSQL shipped inside the server package (<InstallDir>\pgsql). With -BundledPostgres the script
    # creates the database cluster, registers its Windows service and generates the superuser password itself.
    [switch] $BundledPostgres,
    [string] $PgBinDir,
    [string] $PgDataDir,
    [string] $PgServiceName = 'HotelPOSDb'
)

$ErrorActionPreference = 'Stop'

# One clean "ERROR: <reason>" line as the last output when the script stops: the installer shows it in its dialog
# (PowerShell's own error dump is wrapped and ends with stack lines) and configure-server.log keeps it.
trap {
    # The script line goes first (configure-server.log keeps it for support); the installer dialog shows from "ERROR:" on.
    Write-Host "(stopped at script line $($_.InvocationInfo.ScriptLineNumber): $("$($_.InvocationInfo.Line)".Trim()))"
    Write-Host "ERROR: $($_.Exception.Message)"
    exit 1
}

if ($SettingsFile) {
    # Resolve via SessionState while using .NET IO so Windows PowerShell 5.1 does not hit
    # NormalizeRelativePathHelperArgumentError on 8.3 short %TEMP% paths (e.g. C:\Users\JEEVAJ~1) under a spaced profile.
    $resolvedSettings = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SettingsFile)
    $handover = [System.IO.File]::ReadAllText($resolvedSettings) | ConvertFrom-Json
    [System.IO.File]::Delete($resolvedSettings)
    foreach ($name in 'DbHost', 'DbPort', 'Database', 'DbUser', 'DbPassword', 'SuperuserPassword', 'AdminPassword', 'Port', 'HttpsPort', 'CertificatePath', 'CertificatePassword', 'DataRoot') {
        if ($null -ne $handover.$name -and "$($handover.$name)" -ne '') { Set-Variable -Name $name -Value $handover.$name }
    }
}

if ($SettingsFile -and "$($handover.BundledPostgres)" -eq '1') { $BundledPostgres = $true }

$exe = Join-Path $InstallDir 'HotelPOS.Api.exe'
$template = Join-Path $InstallDir 'appsettings.Production.template.json'
$target = Join-Path $InstallDir 'appsettings.Production.json'
if (-not (Test-Path $exe)) { throw "HotelPOS.Api.exe not found in $InstallDir." }

# ---------------------------------------------------------------- bundled PostgreSQL (Phase 26; hardened for 0.2.1)
function Get-ListenerOnPort([int] $port) {
    # Who listens on this TCP port (any address)? Returns the owning process names, or an empty list when free.
    $found = @()
    try {
        $found = @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction Stop | ForEach-Object {
            $p = Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue
            if ($p) { $p.ProcessName } else { "pid $($_.OwningProcess)" }
        })
    } catch {
        # Get-NetTCPConnection is missing or failed: fall back to trying to bind the port.
        try {
            $l = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, $port)
            $l.Start(); $l.Stop()
        } catch { $found = @('another program') }
    }
    return @($found | Select-Object -Unique)
}

function Get-PgLogTail([string] $dataDir, [int] $lines = 8) {
    $newest = Get-ChildItem (Join-Path $dataDir 'log') -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $newest) { return '' }
    $tail = (Get-Content $newest.FullName -Tail $lines -ErrorAction SilentlyContinue | ForEach-Object { if ("$_".Length -gt 220) { "$_".Substring(0, 220) } else { "$_" } }) -join "`n"
    return "Last lines of $($newest.FullName):`n$tail"
}

if ($BundledPostgres) {
    if (-not $PgBinDir) { $PgBinDir = Join-Path $InstallDir 'pgsql\bin' }
    if (-not $PgDataDir) { $PgDataDir = Join-Path $DataRoot 'pg\data' }
    $initdbExe = Join-Path $PgBinDir 'initdb.exe'
    if (-not (Test-Path $initdbExe)) { throw "The bundled PostgreSQL was not found in $PgBinDir." }
    $DbHost = 'localhost'
    $pgRoot = Split-Path $PgDataDir -Parent
    $passwordFile = Join-Path $pgRoot 'postgres-password.txt'
    New-Item -ItemType Directory -Force $pgRoot | Out-Null
    $pgConf = Join-Path $PgDataDir 'postgresql.conf'
    # SIDs, so the rules work on every Windows language: SYSTEM, Administrators, NETWORK SERVICE (the account of HotelPOSDb).
    $pgAcl = @('*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-20:(OI)(CI)M')

    # Pre-flight 1: initdb must be able to start at all. A missing Visual C++ runtime (exit 0xC0000135) ends it before it
    # prints anything; the server installer installs the runtime first, this catches a manual re-run on a bare PC.
    $previous = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $probeText = (& $initdbExe --version 2>&1 | ForEach-Object { "$_" }) -join ' '
    $probeExit = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($probeExit -ne 0 -or $probeText -notmatch 'initdb') {
        $hex = '0x{0:X8}' -f $probeExit
        throw "The bundled PostgreSQL cannot start on this PC (initdb --version exit code $hex$(if ($probeText) { ": $probeText" })). The usual cause is the missing Microsoft Visual C++ 2015-2022 x64 runtime (0xC0000135): install it from https://aka.ms/vs/17/release/vc_redist.x64.exe, then run this script again."
    }

    # Pre-flight 2: a cluster is complete only when PG_VERSION and global\pg_control both exist (initdb writes PG_VERSION
    # first, so a killed initdb leaves PG_VERSION without pg_control). Anything else in the data folder is the leftover of
    # a failed attempt: it is emptied (this folder only) so initdb can run; a complete cluster is never touched.
    $complete = (Test-Path (Join-Path $PgDataDir 'PG_VERSION')) -and (Test-Path (Join-Path $PgDataDir 'global\pg_control'))
    if (-not $complete -and (Test-Path $PgDataDir) -and (Get-ChildItem $PgDataDir -Force -ErrorAction SilentlyContinue)) {
        $dbSvc = Get-Service -Name $PgServiceName -ErrorAction SilentlyContinue
        if ($dbSvc -and $dbSvc.Status -ne 'Stopped') { Stop-Service -Name $PgServiceName -Force -ErrorAction SilentlyContinue }
        Get-Process -Name postgres -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -like "$PgBinDir*" } | Stop-Process -Force -ErrorAction SilentlyContinue
        Write-Host "Removing the leftovers of an earlier failed attempt from $PgDataDir (no complete database cluster there)."
        Get-ChildItem $PgDataDir -Force | Remove-Item -Recurse -Force
    }

    # Port: the one the cluster already uses, else the requested one. When another program holds it, the next free port
    # is used and written into postgresql.conf AND the API connection string (the wizard's 5432 is only the preferred value).
    if ($complete -and (Test-Path $pgConf)) {
        $conf = Select-String -Path $pgConf -Pattern '^\s*port\s*=\s*(\d+)' | Select-Object -Last 1
        if ($conf) { $DbPort = [int]$conf.Matches[0].Groups[1].Value }
    }
    $ownService = Get-Service -Name $PgServiceName -ErrorAction SilentlyContinue
    $ownRunning = $ownService -and $ownService.Status -eq 'Running'
    $busy = Get-ListenerOnPort $DbPort
    if ($busy.Count -gt 0 -and -not $ownRunning) {
        $requested = $DbPort
        $DbPort = ($DbPort + 1)..($DbPort + 20) | Where-Object { (Get-ListenerOnPort $_).Count -eq 0 } | Select-Object -First 1
        if (-not $DbPort) { throw "TCP port $requested is used by $($busy -join ', ') and no free port was found next to it. Stop that program (often another PostgreSQL) and run this script again." }
        Write-Host "TCP port $requested is used by $($busy -join ', '); the bundled PostgreSQL will use port $DbPort instead (written to postgresql.conf and the HotelPOS connection string)."
    }

    if (-not $complete) {
        # A new cluster. PostgreSQL refuses to run with administrator rights, so initdb runs as the service account
        # (NetworkService) through a one-off scheduled task; the data folder is handed to that account first.
        if (-not $SuperuserPassword) {
            $pwBytes = New-Object byte[] 18
            [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($pwBytes)
            $SuperuserPassword = ([Convert]::ToBase64String($pwBytes) -replace '[^A-Za-z0-9]', 'x')
        }
        # Kept for the technician (restore, psql): readable by Administrators and SYSTEM only, like the settings file.
        Set-Content -Path $passwordFile -Value $SuperuserPassword -Encoding ASCII -NoNewline
        & icacls $pgRoot /inheritance:r /grant:r $pgAcl | Out-Null
        New-Item -ItemType Directory -Force $PgDataDir | Out-Null
        $initLog = Join-Path $pgRoot 'initdb.log'
        $initDone = Join-Path $pgRoot 'initdb.done'
        Remove-Item $initLog, $initDone -Force -ErrorAction SilentlyContinue
        $initPwFile = Join-Path $pgRoot 'initdb-password.tmp'
        Copy-Item $passwordFile $initPwFile -Force
        # schtasks limits the task command to 261 characters, so the initdb command line lives in a small batch file.
        # initdb.done receives initdb's exit code when it has finished: the signal to stop waiting (the task state alone is
        # not one: a task that is still "Queued" looks neither running nor finished).
        $initCmdFile = Join-Path $pgRoot 'initdb.cmd'
        Set-Content -Path $initCmdFile -Encoding ASCII -Value "@echo off`r`n`"$initdbExe`" -D `"$PgDataDir`" -U postgres -A scram-sha-256 --pwfile=`"$initPwFile`" -E UTF8 --locale=C > `"$initLog`" 2>&1`r`necho %ERRORLEVEL%> `"$initDone`"`r`n"
        $scheduler = Get-Service -Name Schedule -ErrorAction SilentlyContinue
        if ($scheduler -and $scheduler.Status -ne 'Running') { Start-Service -Name Schedule }
        # The task is registered from XML so its settings are explicit: a task made with plain "schtasks /Create" will not
        # start while a laptop runs on battery (it stays "Queued" for ever; seen on clients' laptops), stops after 72 hours
        # and waits for idle time. It has no trigger: it is only ever started by hand (/Run), as NETWORK SERVICE (S-1-5-20).
        $taskXmlFile = Join-Path $pgRoot 'initdb-task.xml'
        $cmdXml = [Security.SecurityElement]::Escape("`"$initCmdFile`"")
        $taskXml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Triggers />
  <Principals><Principal id="Author"><UserId>S-1-5-20</UserId><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT15M</ExecutionTimeLimit>
    <Priority>5</Priority>
  </Settings>
  <Actions Context="Author"><Exec><Command>$cmdXml</Command></Exec></Actions>
</Task>
"@
        [IO.File]::WriteAllText($taskXmlFile, $taskXml, [Text.Encoding]::Unicode)
        $previousEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'   # schtasks failures arrive on stderr (2>&1) and must not stop the script here
        $taskInfo = ''
        $viaTask = $env:HOTELPOS_INITDB_DIRECT -ne '1'   # 1 = test switch: skip the task and run initdb directly
        if ($viaTask) {
            $created = & schtasks /Create /F /TN 'HotelPOS-initdb' /XML $taskXmlFile 2>&1
            $createdText = ($created | ForEach-Object { "$_" }) -join ' '
            if ($LASTEXITCODE -ne 0 -and $createdText -notmatch 'SUCCESS') { Write-Host "Could not create the one-off initdb task ($createdText); running initdb directly."; $viaTask = $false }
        }
        if ($viaTask) {
            $started = & schtasks /Run /TN 'HotelPOS-initdb' 2>&1
            if ($LASTEXITCODE -ne 0) { Write-Host "Could not start the initdb task ($(($started | ForEach-Object { "$_" }) -join ' ')); running initdb directly."; $viaTask = $false }
        }
        $taskStart = Get-Date
        while ($viaTask -and -not (Test-Path $initDone)) {
            Start-Sleep -Seconds 3
            $taskInfo = (& schtasks /Query /TN 'HotelPOS-initdb' /V /FO LIST 2>&1 | Select-String 'Last Run Result|Status:' | ForEach-Object { "$($_.Line)".Trim() }) -join '; '
            $age = ((Get-Date) - $taskStart).TotalSeconds
            # The task ended without writing the marker (the batch file could not run at all): stop waiting.
            if ($taskInfo -match 'Status:\s+Ready' -and $taskInfo -match 'Last Run Result:\s+(-?\d+)' -and $Matches[1] -notin '267009', '267010', '267011' -and -not (Test-Path $initDone)) {
                Start-Sleep -Seconds 2; break
            }
            # Task Scheduler has not started the batch file (no initdb.log yet and not "Running") within 60 s: give up on it.
            if ($age -gt 60 -and -not (Test-Path $initLog) -and $taskInfo -notmatch 'Status:\s+Running') {
                Write-Host "Task Scheduler did not start the initdb task within 60 seconds ($taskInfo); running initdb directly."
                $viaTask = $false; break
            }
            if ($age -gt 360) { break }
        }
        if (-not $viaTask) {
            & schtasks /End /TN 'HotelPOS-initdb' 2>&1 | Out-Null
            & schtasks /Delete /F /TN 'HotelPOS-initdb' 2>&1 | Out-Null
            # initdb gives up administrator rights itself on Windows (restricted token) and the data folder inherits the
            # NETWORK SERVICE rights from its parent, so the service can use what it creates.
            if (Test-Path $PgDataDir) { Get-ChildItem $PgDataDir -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue }
            Remove-Item $initLog, $initDone -Force -ErrorAction SilentlyContinue
            $previous = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
            & cmd.exe /c "`"$initCmdFile`"" 2>&1 | Out-Null
            $ErrorActionPreference = $previous
        }
        $ErrorActionPreference = $previousEap
        $initExit = if (Test-Path $initDone) { ([IO.File]::ReadAllText($initDone) -replace '\D', '') } else { $null }
        & schtasks /Delete /F /TN 'HotelPOS-initdb' 2>&1 | Out-Null
        Remove-Item $taskXmlFile -Force -ErrorAction SilentlyContinue
        Remove-Item $initPwFile, $initCmdFile -Force -ErrorAction SilentlyContinue
        if (-not ((Test-Path (Join-Path $PgDataDir 'PG_VERSION')) -and (Test-Path (Join-Path $PgDataDir 'global\pg_control')))) {
            $said = if ((Test-Path $initLog) -and (Get-Item $initLog).Length -gt 0) { (Get-Content $initLog | Select-Object -Last 3) -join ' ' } else { 'initdb wrote nothing (it never started, or the Microsoft Visual C++ runtime is missing and it exits before it prints anything)' }
            $ran = if ($null -ne $initExit) { "initdb exit code $initExit" } else { 'initdb did not finish within 6 minutes or never started (Task Scheduler, antivirus scanning the new files?)' }
            throw "initdb did not create the database cluster. $said. $ran. Task: $taskInfo. Fix the cause, then run scripts\configure-server.ps1 again: it cleans this failed attempt itself. Details: $initLog"
        }
        Remove-Item $initDone -Force -ErrorAction SilentlyContinue
        # Whichever account ran initdb (NETWORK SERVICE through the task, or the administrator directly), the service account
        # must be able to write the cluster.
        & icacls $PgDataDir /grant:r '*S-1-5-20:(OI)(CI)M' /T /C /Q | Out-Null
        Add-Content -Path $pgConf -Encoding ASCII -Value @"

# HotelPOS (written by configure-server.ps1): local connections only, the API port is opened instead.
listen_addresses = 'localhost'
port = $DbPort
logging_collector = on
log_directory = 'log'
"@
        Write-Host "PostgreSQL cluster created in $PgDataDir."
    } else {
        # The postgres password is only needed to (re)create the HotelPOS role and database, i.e. when -DbPassword is given.
        # A re-run or upgrade with the password fields left empty keeps the existing role and settings (0.2.0 stopped here
        # with "A password for the HotelPOS database role is needed together with the postgres password").
        if ($DbPassword -and -not $SuperuserPassword -and (Test-Path $passwordFile)) { $SuperuserPassword = ([IO.File]::ReadAllText($passwordFile)).Trim() }
        # Re-run on an existing cluster: make sure the service account can still write it, and keep our port line in step.
        & icacls $pgRoot /inheritance:r /grant:r $pgAcl | Out-Null
        & icacls $PgDataDir /grant:r '*S-1-5-20:(OI)(CI)M' /T /C /Q | Out-Null
        $text = Get-Content $pgConf -Raw
        if ($text -match '(?m)^port\s*=\s*\d+') { $text = $text -replace '(?m)^port\s*=\s*\d+', "port = $DbPort" } else { $text += "`r`nport = $DbPort`r`n" }
        Set-Content -Path $pgConf -Value $text -Encoding ASCII -NoNewline
        Write-Host "Reusing the existing PostgreSQL cluster in $PgDataDir."
    }

    # The Windows service: (re)registered when missing or when it points somewhere else than this installation.
    $svcKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$PgServiceName"
    if (Test-Path $svcKey) {
        $imagePath = (Get-ItemProperty $svcKey).ImagePath
        $imageNorm = ($imagePath -replace '/', '\')   # pg_ctl may write the paths with forward slashes
        if ($imageNorm.IndexOf($PgBinDir, [StringComparison]::OrdinalIgnoreCase) -lt 0 -or $imageNorm.IndexOf($PgDataDir, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            Write-Host "Service $PgServiceName pointed to '$imagePath'; registering it again for this installation."
            Stop-Service -Name $PgServiceName -Force -ErrorAction SilentlyContinue
            & sc.exe delete $PgServiceName | Out-Null
            for ($i = 0; $i -lt 15 -and (Get-Service -Name $PgServiceName -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Seconds 1 }
        }
    }
    if (-not (Get-Service -Name $PgServiceName -ErrorAction SilentlyContinue)) {
        # Runs as NT AUTHORITY\NetworkService (pg_ctl's default), the account that owns and may write the data folder.
        & (Join-Path $PgBinDir 'pg_ctl.exe') register -N $PgServiceName -D $PgDataDir -S auto -w | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "pg_ctl could not register the Windows service $PgServiceName." }
        & sc.exe description $PgServiceName 'PostgreSQL database for HotelPOS (bundled with the server).' | Out-Null
        & sc.exe failure $PgServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
    }
    $startError = ''
    if ((Get-Service -Name $PgServiceName).Status -ne 'Running') {
        try { Start-Service -Name $PgServiceName -ErrorAction Stop } catch { $startError = $_.Exception.Message }
    }
    $ready = $false
    $readyDeadline = (Get-Date).AddSeconds(60)
    while (-not $ready -and (Get-Date) -lt $readyDeadline) {
        & (Join-Path $PgBinDir 'pg_isready.exe') -h localhost -p $DbPort -q 2>$null
        $ready = ($LASTEXITCODE -eq 0)
        if (-not $ready) { Start-Sleep -Seconds 2 }
    }
    if (-not $ready) {
        $events = ''
        try {
            $events = (Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'PostgreSQL' } -MaxEvents 3 -ErrorAction Stop |
                ForEach-Object { ($_.Message -replace '\s+', ' ').Trim() } | ForEach-Object { if ($_.Length -gt 220) { $_.Substring(0, 220) } else { $_ } }) -join ' | '
        } catch { }
        $logText = Get-PgLogTail $PgDataDir 8
        $state = (Get-Service -Name $PgServiceName -ErrorAction SilentlyContinue).Status
        $detail = "$(if ($startError) { "Windows said: $startError`n" })$(if ($logText) { "$logText`n" })$(if ($events) { "Windows Event Log (PostgreSQL): $events`n" })"
        throw "The bundled PostgreSQL service $PgServiceName did not start within 60 seconds (state: $state, port $DbPort; data folder $PgDataDir).`n$detail`nLikely causes: another PostgreSQL or program on port $DbPort; a half-created cluster from an earlier failed attempt (run scripts\configure-server.ps1 again, it cleans that up); the Microsoft Visual C++ 2015-2022 x64 runtime is missing; the folder permissions of $pgRoot (NETWORK SERVICE needs Modify); antivirus blocking pgsql\bin\postgres.exe. See docs\ops\05-troubleshooting.md."
    }
    Write-Host "PostgreSQL service '$PgServiceName' running on port $DbPort."
}

# Fail with a useful message now rather than a service that keeps restarting.
$probe = New-Object Net.Sockets.TcpClient
try {
    if (-not $probe.ConnectAsync($DbHost, $DbPort).Wait(5000)) { throw 'timeout' }
} catch {
    throw "PostgreSQL is not reachable at ${DbHost}:$DbPort. Install or start PostgreSQL first."
} finally {
    $probe.Dispose()
}

# With the superuser password the role and database are made here, so a new installation needs no psql session.
if ($SuperuserPassword) {
    if (-not $DbPassword) { throw 'A password for the HotelPOS database role is needed together with the postgres password (-DbPassword).' }
    & (Join-Path $PSScriptRoot 'new-database.ps1') -DbHost $DbHost -DbPort $DbPort -Database $Database -DbUser $DbUser `
        -DbPassword $DbPassword -SuperuserPassword $SuperuserPassword
}

# Try the HotelPOS role's own credentials now (when psql is available) instead of letting the service discover a
# missing role or wrong password after a two-minute wait.
if ($DbPassword) {
    $psqlExe = Join-Path $InstallDir 'pgsql\bin\psql.exe'
    if (-not (Test-Path $psqlExe)) { $psqlExe = (Get-Command psql.exe -ErrorAction SilentlyContinue).Source }
    if (-not $psqlExe) {
        $psqlExe = Get-ChildItem "$env:ProgramFiles\PostgreSQL" -Directory -ErrorAction SilentlyContinue |
            Sort-Object { [int]($_.Name -replace '\D', '0') } -Descending |
            ForEach-Object { Join-Path $_.FullName 'bin\psql.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if ($psqlExe) {
        $env:PGPASSWORD = $DbPassword
        $previous = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        $check = & $psqlExe -h $DbHost -p $DbPort -U $DbUser -d postgres -At -c 'select 1' 2>&1
        $ErrorActionPreference = $previous
        Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
        if ($LASTEXITCODE -ne 0) {
            $said = (($check | ForEach-Object { "$_" }) -join ' ').Trim()
            throw "PostgreSQL refuses the HotelPOS role '$DbUser' with this password ($said). On a new installation enter the postgres (superuser) password on the Database page, or run scripts\new-database.ps1, so the role and database are created."
        }
        Write-Host "Database role '$DbUser' accepted by PostgreSQL."

        # The migrations create btree_gist as this role (Phase 40; a trusted extension, so the database owner may). Prove it
        # now: a refusal is a clear message here, whereas in the service it is a start-up failure that keeps restarting.
        $env:PGPASSWORD = $DbPassword
        $ErrorActionPreference = 'Continue'
        $ext = & $psqlExe -h $DbHost -p $DbPort -U $DbUser -d $Database -At -c 'CREATE EXTENSION IF NOT EXISTS btree_gist' 2>&1
        $extExit = $LASTEXITCODE
        $ErrorActionPreference = $previous
        Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
        $extText = (($ext | ForEach-Object { "$_" }) -join ' ').Trim()
        if ($extExit -eq 0) {
            Write-Host 'PostgreSQL extension btree_gist is available.'
        } elseif ($extText -match 'database ".*" does not exist') {
            Write-Warning "Database '$Database' does not exist yet; the btree_gist check was skipped."
        } else {
            throw "The HotelPOS role '$DbUser' cannot create the PostgreSQL extension btree_gist in database '$Database' ($extText). HotelPOS needs it for seat reservations. Make '$DbUser' the owner of the database (PostgreSQL 13 or later), install the PostgreSQL 'contrib' package, or run once as the postgres user, connected to '$Database': CREATE EXTENSION IF NOT EXISTS btree_gist;"
        }
    }
}

$settings = Get-Content $template -Raw | ConvertFrom-Json
$existing = if (Test-Path $target) { Get-Content $target -Raw | ConvertFrom-Json } else { $null }

function Quote-ConnectionValue([string] $value) {
    # Npgsql accepts quoted values; quoting keeps ';' and '=' inside a password from splitting the string.
    if ($value -match "[;='`"\s]") { return "'" + $value.Replace("'", "''") + "'" }
    return $value
}

if ($DbPassword) {
    $settings.ConnectionStrings.HotelPOS = "Host=$DbHost;Port=$DbPort;Database=$Database;Username=$DbUser;Password=$(Quote-ConnectionValue $DbPassword)"
} elseif ($existing) {
    $settings.ConnectionStrings.HotelPOS = $existing.ConnectionStrings.HotelPOS
    # The bundled PostgreSQL may have moved to another port (the requested one was busy): keep the string in step.
    if ($BundledPostgres) { $settings.ConnectionStrings.HotelPOS = $settings.ConnectionStrings.HotelPOS -replace '(?i)(Port=)\d+', "`${1}$DbPort" }
} else {
    throw 'A database password is needed on the first configuration (-DbPassword).'
}

if ($existing -and $existing.Jwt.SigningKey -and $existing.Jwt.SigningKey -notlike '<*') {
    $settings.Jwt.SigningKey = $existing.Jwt.SigningKey
} else {
    $bytes = New-Object byte[] 48
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $settings.Jwt.SigningKey = [Convert]::ToBase64String($bytes)
}

# Only used when the admin account is first created; afterwards the password is changed in the app. Never a default:
# the server refuses to create the administrator without one (anything on the LAN could sign in with a known password).
$settings.Seed.AdminPassword = if ($AdminPassword) { $AdminPassword } elseif ($existing) { $existing.Seed.AdminPassword } else {
    throw 'The first administrator password is needed on a new installation (-AdminPassword). It must be changed at the first sign-in.'
}
# Plain HTTP stays for the Windows terminals; HTTPS (phones, PWA install) is on 5001. A "Urls" value would override
# the Kestrel endpoints, so it is cleared (the base appsettings.json has one for Development).
$settings.Urls = ''

# Certificate: given (-CertificatePath), else kept from the previous configuration, else a LAN certificate is created.
$certPath = $CertificatePath
$certPassword = $CertificatePassword
$keptCert = if ($existing) { $existing.Kestrel.Endpoints.Https.Certificate } else { $null }
if (-not $certPath -and $keptCert -and $keptCert.Path -and $keptCert.Path -notlike '<*') {
    $certPath = $keptCert.Path
    if (-not $certPassword) { $certPassword = $keptCert.Password }
}
if (-not $certPath) {
    $pfxBytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($pfxBytes)
    $certPassword = [Convert]::ToBase64String($pfxBytes)
    $names = @([Net.Dns]::GetHostName()) + @(
        Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } |
            ForEach-Object { $_.IPAddress })
    $certFolder = Join-Path $DataRoot 'Api'
    & (Join-Path $PSScriptRoot 'new-lan-certificate.ps1') -DnsNames $names `
        -PfxPassword (ConvertTo-SecureString $certPassword -AsPlainText -Force) -OutputFolder $certFolder
    $certPath = Join-Path $certFolder 'hotelpos.pfx'
}
if (-not (Test-Path $certPath)) { throw "Certificate file not found: $certPath" }
if (-not $certPassword) { throw 'A certificate password is needed (-CertificatePassword).' }
$settings.Kestrel.Endpoints.Http.Url = "http://0.0.0.0:$Port"
$settings.Kestrel.Endpoints.Https.Url = "https://0.0.0.0:$HttpsPort"
$settings.Kestrel.Endpoints.Https.Certificate.Path = $certPath
$settings.Kestrel.Endpoints.Https.Certificate.Password = $certPassword
$settings.Logging.Directory = Join-Path $DataRoot 'Api\logs'
$settings.Media.RootPath = Join-Path $DataRoot 'Api\media'

# Backups run pg_dump from the bundled PostgreSQL when the server carries one (Phase 26).
$bundledBin = Join-Path $InstallDir 'pgsql\bin'
if (Test-Path (Join-Path $bundledBin 'pg_dump.exe')) {
    if (-not $settings.PSObject.Properties['Backup']) { $settings | Add-Member -NotePropertyName Backup -NotePropertyValue ([pscustomobject]@{}) }
    if ($settings.Backup.PSObject.Properties['PgBinPath']) { $settings.Backup.PgBinPath = $bundledBin }
    else { $settings.Backup | Add-Member -NotePropertyName PgBinPath -NotePropertyValue $bundledBin }
}

foreach ($folder in $settings.Logging.Directory, $settings.Media.RootPath, (Join-Path $DataRoot 'Backups')) {
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
}

$settings | ConvertTo-Json -Depth 10 | Set-Content -Path $target -Encoding UTF8
# Administrators and SYSTEM only: the file holds the database and certificate passwords and the token signing key.
& icacls $target /inheritance:r /grant:r '*S-1-5-32-544:F' '*S-1-5-18:F' | Out-Null
Write-Host "Settings written to $target"

if ($ConfigOnly) { return }

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne 'Stopped') { Stop-Service -Name $ServiceName -Force }
    & sc.exe config $ServiceName binPath= "`"$exe`"" start= auto | Out-Null
} else {
    New-Service -Name $ServiceName -DisplayName 'HotelPOS API' -BinaryPathName "`"$exe`"" -StartupType Automatic `
        -Description 'HotelPOS restaurant server (REST API, real-time hub, scheduled backups).' | Out-Null
}

# Restart after a crash or a failed start-up check (e.g. PostgreSQL not up yet after a power cut).
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
& (Join-Path $PSScriptRoot 'create-firewall-rule.ps1') -Port $Port -Https -HttpsPort $HttpsPort

Start-Service -Name $ServiceName
Write-Host "Service '$ServiceName' started; waiting for http://localhost:$Port/health ..."
for ($i = 0; $i -lt 60; $i++) {
    try {
        $health = Invoke-RestMethod "http://localhost:$Port/health" -TimeoutSec 5
        Write-Host "Server is up: $($health.data.status)"
        return
    } catch {
        Start-Sleep -Seconds 2
    }
}

# Quote the server's own reason (the log line after "cannot start"): usually a database role, database or password
# that does not exist yet (docs/ops/01 § 3), so the technician sees it here instead of hunting for the log.
$logDir = $settings.Logging.Directory
$reason = Get-ChildItem $logDir -Filter 'api-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
    ForEach-Object { Select-String -Path $_.FullName -Pattern 'cannot start' | Select-Object -Last 1 | ForEach-Object { ($_.Line -split 'cannot start: ', 2)[-1] } }
$state = (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue).Status
throw "The service did not answer /health within 2 minutes (service state: $state). $(if ($reason) { "Reason from the log: $reason" } else { "See $logDir." })"
