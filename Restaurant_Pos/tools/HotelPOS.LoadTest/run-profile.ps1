<#
Runs one load-test profile against a throwaway API + database on this PC and leaves a JSON result.

  .\tools\HotelPOS.LoadTest\run-profile.ps1 -Profile small -Minutes 3 -MenuItems 200 -Machine "i5-1235U 12c 16GB" -OutDir <folder>

What it does: creates database hotelpos_perf_<label> on the PostgreSQL named by the HOTELPOS_TEST_POSTGRES user variable,
starts the API (Release, demo data) on 127.0.0.1:<Port>, runs HotelPOS.LoadTest with the profile, stops the API and drops the
database. It only ever drops databases whose name starts with "hotelpos_perf_". Never point it at a live venue.
#>
param(
    [ValidateSet('small', 'medium', 'large', 'stress')][string]$Profile = 'small',
    [double]$Minutes = 3,
    [int]$MenuItems = 0,
    [int]$ThinkMs = 0,   # pause between one client's cycles: 0 = flat out (finds the ceiling), 10000 = a busy, realistic pace
    [string]$Label,
    [string]$Machine = 'unspecified',
    [Parameter(Mandatory)][string]$OutDir,
    [int]$Port = 5099,
    [int]$Clients = 0,      # 0 = the profile's own client count
    [switch]$NoStagger,     # every client starts its first cycle at once (cold burst)
    [switch]$KeepDatabase   # leave the throwaway database in place after the run (for SQL checks); the caller must drop it
    ,[int]$WindowSeconds = 0   # soak: also write <label>.windows.csv with p50/p95/p99 per time window
    ,[switch]$Reports           # after the load, time the common reports (cold + warm) on the database the run just filled
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if (-not $Label) { $Label = "$Profile-m$MenuItems" }
$database = ('hotelpos_perf_' + ($Label -replace '[^a-zA-Z0-9]', '_')).ToLowerInvariant()
$admin = [Environment]::GetEnvironmentVariable('HOTELPOS_TEST_POSTGRES', 'User')
if (-not $admin) { throw 'HOTELPOS_TEST_POSTGRES is not set (User environment variable).' }
$parts = @{}
foreach ($p in $admin.Split(';', [StringSplitOptions]::RemoveEmptyEntries)) { $k, $v = $p.Split('=', 2); $parts[$k.Trim()] = $v }
$pgHost = $parts['Host']; $pgPort = $parts['Port']; $pgUser = $parts['Username']
$env:PGPASSWORD = $parts['Password']
$env:PGOPTIONS = '-c client_min_messages=warning' # "database does not exist, skipping" is a NOTICE, not an error
$psql = 'C:\Program Files\PostgreSQL\18\bin\psql.exe'
if (-not (Test-Path $psql)) { $psql = (Get-Command psql).Source }
# Windows PowerShell 5.1 drops the double quotes of a native argument unless they are escaped.
function Invoke-Sql([string]$sql, [string]$on = 'postgres') { & $psql -h $pgHost -p $pgPort -U $pgUser -d $on -v ON_ERROR_STOP=1 -q -c ($sql -replace '"', '\"') | Out-Null }

New-Item -ItemType Directory -Force $OutDir | Out-Null
if ($database -notlike 'hotelpos_perf_*') { throw 'Refusing to touch a database that is not a hotelpos_perf_ one.' }
Invoke-Sql "DROP DATABASE IF EXISTS $database WITH (FORCE)"
Invoke-Sql "CREATE DATABASE $database"

$env:ConnectionStrings__HotelPOS = "Host=$pgHost;Port=$pgPort;Database=$database;Username=$pgUser;Password=$($parts['Password'])"
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Seed__DemoData = 'true'
$env:Seed__AdminPassword = 'Admin@123'
$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$apiLog = Join-Path $OutDir "$Label-api.log"
# --urls after "--" is the only reliable way to bind: the API otherwise listens on 0.0.0.0:5000 whatever ASPNETCORE_URLS says.
$api = Start-Process dotnet -ArgumentList @('run', '-c', 'Release', '--no-launch-profile', '--project', (Join-Path $root 'src\HotelPOS.Api'), '--', '--urls', "http://127.0.0.1:$Port") `
    -WorkingDirectory $root -PassThru -WindowStyle Hidden -RedirectStandardOutput $apiLog -RedirectStandardError ($apiLog + '.err')
try {
    $ready = $false
    for ($i = 0; $i -lt 180 -and -not $ready; $i++) {
        Start-Sleep -Seconds 1
        try { $ready = (Invoke-WebRequest "http://127.0.0.1:$Port/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch { }
    }
    if (-not $ready) { throw "The API did not become healthy within 3 minutes (see $apiLog)." }

    # The API makes a scheduled backup a minute after it starts, into C:\ProgramData\HotelPOS\Backups: a throwaway database must
    # never write there. Both settings live in the database, so switch them off now, well inside that minute.
    $backupFolder = Join-Path $env:TEMP 'hotelpos-perf-backups'
    Invoke-Sql "UPDATE ""Settings"" SET ""Value"" = 'false' WHERE ""Key"" = 'BackupEnabled'" $database
    Invoke-Sql "UPDATE ""Settings"" SET ""Value"" = '$($backupFolder -replace "'", "''")' WHERE ""Key"" = 'BackupPath'" $database

    $out = Join-Path $OutDir "$Label.json"
    & dotnet run -c Release --project (Join-Path $root 'tools\HotelPOS.LoadTest') -- `
        --api "http://127.0.0.1:$Port" --profile $Profile --minutes $Minutes --seed-menu $MenuItems --think-ms $ThinkMs $(if ($Clients -gt 0) { "--clients", $Clients }) $(if ($NoStagger) { "--no-stagger" }) $(if ($WindowSeconds -gt 0) { "--window-seconds", $WindowSeconds }) $(if ($Reports) { "--reports" }) --label $Label --machine $Machine --out $out `
        | Tee-Object -FilePath (Join-Path $OutDir "$Label.txt")
}
finally {
    if ($api -and -not $api.HasExited) { & taskkill /PID $api.Id /T /F | Out-Null }
    Start-Sleep -Seconds 2
    if ($KeepDatabase) { Write-Host "Database $database kept (drop it yourself)." }
    else { try { Invoke-Sql "DROP DATABASE IF EXISTS $database WITH (FORCE)" } catch { Write-Warning "Could not drop $database : $_" } }
    Remove-Item Env:PGPASSWORD, Env:PGOPTIONS -ErrorAction SilentlyContinue
}
