<#
.SYNOPSIS
  Moves the EdgeAI development data into the PostgreSQL service installed on this PC and connects the API to it.

.DESCRIPTION
  1. Creates a login role and a database on the local server (default localhost:5432, database "edgeai").
  2. Copies all tables and rows from the source database (default: edgeai_demo on the throw-away server, port 5433).
  3. Copies the files the rows refer to: model/package storage, package signing keys and the device CA.
  4. Saves the connection string and the folders in the .NET user secrets of the API (outside the repository).

  The source is only read. An existing target database is never overwritten: the script stops, or with -Replace
  it keeps the old database under the name <database>_before_<time>.

  The password of the PostgreSQL administrator is asked for and is not stored. The password of the application role is
  generated; it exists only in the user secrets file.

  Start it with the call operator (&) as below. "powershell -File" fails on PCs where policy puts the shell in
  Constrained Language Mode.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -Command "& 'D:\tmp\edgeai-frontend\scripts\setup-local-postgres.ps1'"

.EXAMPLE
  powershell -ExecutionPolicy Bypass -Command "& 'D:\tmp\edgeai-frontend\scripts\setup-local-postgres.ps1' -Replace"

  Takes a fresh copy later. Stop the API first.
#>
[CmdletBinding()]
param(
    [int]$TargetPort = 5432,
    [string]$Database = 'edgeai',
    [string]$AppRole = 'edgeai',
    [string]$AdminUser = 'postgres',
    [int]$SourcePort = 5433,
    [string]$SourceDatabase = 'edgeai_demo',
    [string]$SourceUser = 'postgres',
    [string]$SourceFiles = 'D:\tmp\edgeai-demo',
    [string]$PgBin = 'C:\Program Files\PostgreSQL\17\bin',
    [switch]$Replace
)

$ErrorActionPreference = 'Stop'
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$secretsFile = Join-Path $env:APPDATA 'Microsoft\UserSecrets\edgeai-api-dev\secrets.json'
$filesTarget = Join-Path $env:LOCALAPPDATA 'edgeai\local'
$dumpFile = Join-Path ([IO.Path]::GetTempPath()) "edgeai_$stamp.dump"

foreach ($name in $Database, $AppRole) {
    if ($name -notmatch '^[a-z][a-z0-9_]{0,40}$') { throw "'$name' is not a valid name: use lower-case letters, digits and underscores." }
}
foreach ($tool in 'psql', 'pg_dump', 'pg_restore') {
    if (-not (Test-Path (Join-Path $PgBin "$tool.exe"))) { throw "$tool.exe not found in $PgBin. Pass the folder with -PgBin." }
}
foreach ($folder in 'storage', 'keys', 'ca') {
    if (-not (Test-Path (Join-Path $SourceFiles $folder))) { throw "Folder $(Join-Path $SourceFiles $folder) not found. Pass the stack folder with -SourceFiles." }
}

$sourceFull = [IO.Path]::GetFullPath($SourceFiles).TrimEnd('\') + '\'
$targetFull = [IO.Path]::GetFullPath($filesTarget).TrimEnd('\') + '\'
if ($sourceFull.StartsWith($targetFull, 'OrdinalIgnoreCase') -or $targetFull.StartsWith($sourceFull, 'OrdinalIgnoreCase')) { throw "-SourceFiles must not be, contain or lie inside the target folder $filesTarget." }
if ($SourcePort -eq $TargetPort -and $SourceDatabase -eq $Database) { throw 'Source and target are the same database.' }

# SQL goes through standard input: nothing secret on a command line, no quoting problems.
function Invoke-Sql([int]$Port, [string]$User, [string]$Db, [string]$Sql) {
    $rows = $Sql | & (Join-Path $PgBin 'psql.exe') -X -w -q -A -t -v ON_ERROR_STOP=1 -h localhost -p $Port -U $User -d $Db -f -
    if ($LASTEXITCODE -ne 0) { throw "SQL failed on localhost:$Port/$Db (see the message above)." }
    return $rows
}
function Invoke-SourceSql([string]$Sql) { Invoke-Sql $SourcePort $SourceUser $SourceDatabase $Sql }
function Invoke-AdminSql([string]$Sql, [string]$Db = 'postgres') { Invoke-Sql $TargetPort $AdminUser $Db $Sql }

$countSql = @'
select tablename || '=' || (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', schemaname, tablename), false, true, '')))[1]::text
from pg_tables where schemaname = 'public' order by tablename;
'@
function ConvertTo-CountTable($Rows) {
    $table = @{}
    foreach ($row in $Rows) { if ($row) { $name, $count = $row -split '=', 2; $table[$name] = [long]$count } }
    return $table
}

$secrets = [ordered]@{}
if (Test-Path $secretsFile) {
    (Get-Content $secretsFile -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $secrets[$_.Name] = $_.Value }
}

$previousPassword = $env:PGPASSWORD
$roleCreated = $false
$databaseCreated = $false
$renamedTo = $null
$filesRenamedTo = $null
$done = $false
try {
    if (-not $env:PGPASSWORD) {
        $secure = Read-Host "Password of PostgreSQL user '$AdminUser' on localhost:$TargetPort" -AsSecureString
        $env:PGPASSWORD = (New-Object System.Net.NetworkCredential('', $secure)).Password
    }

    Write-Host '1/5 Checking both servers'
    $targetVersion = [int](Invoke-AdminSql 'show server_version_num;')
    $sourceVersion = [int](Invoke-SourceSql 'show server_version_num;')
    if ([math]::Floor($targetVersion / 10000) -lt [math]::Floor($sourceVersion / 10000)) { throw "The target server ($targetVersion) is older than the source ($sourceVersion)." }
    $roleExists = (Invoke-AdminSql "select count(*) from pg_roles where rolname = '$AppRole';") -eq '1'
    $databaseExists = (Invoke-AdminSql "select count(*) from pg_database where datname = '$Database';") -eq '1'

    if ($databaseExists -and -not $Replace) {
        throw "Database '$Database' already exists on port $TargetPort; nothing was changed. Use -Replace for a fresh copy (the old one is kept under another name), or -Database for another name."
    }

    if ($databaseExists) {
        $sessions = [int](Invoke-AdminSql "select count(*) from pg_stat_activity where datname = '$Database';")
        if ($sessions -gt 0) { throw "Database '$Database' is in use by $sessions connection(s); nothing was changed. Stop the API (and close DBeaver/pgAdmin on it), then run again." }
    }

    $appPassword = $null
    if ($roleExists) {
        $saved = [string]$secrets['ConnectionStrings:EdgeAi']
        if ($saved -match "(^|;)Username=$AppRole(;|$)" -and $saved -match '(^|;)Password=([^;]+)') { $appPassword = $Matches[2] }
        else { throw "Role '$AppRole' already exists and its password is not in the user secrets; nothing was changed. Pass another name with -AppRole." }
    }

    Write-Host "2/5 Reading $SourceDatabase (port $SourcePort)"
    $before = ConvertTo-CountTable (Invoke-SourceSql $countSql)
    & (Join-Path $PgBin 'pg_dump.exe') -w -Fc --no-owner --no-privileges -h localhost -p $SourcePort -U $SourceUser -d $SourceDatabase -f $dumpFile
    if ($LASTEXITCODE -ne 0) { throw 'pg_dump failed; the target was not changed.' }

    Write-Host "3/5 Creating and filling $Database (port $TargetPort)"
    if (-not $roleExists) {
        $bytes = New-Object byte[] 24
        $random = [Security.Cryptography.RandomNumberGenerator]::Create()
        $random.GetBytes($bytes)
        $random.Dispose()
        $appPassword = ($bytes | ForEach-Object { $_.ToString('x2') }) -join ''
        # The setting keeps the statement, and with it the password, out of the server log.
        Invoke-AdminSql "set log_statement = 'none'; create role $AppRole login password '$appPassword';" | Out-Null
        $roleCreated = $true
    }
    if ($databaseExists) {
        $backupName = "${Database}_before_$stamp"
        Invoke-AdminSql "alter database $Database rename to $backupName;" | Out-Null
        $renamedTo = $backupName
    }
    Invoke-AdminSql "create database $Database owner $AppRole encoding 'UTF8' locale 'C' template template0;" | Out-Null
    $databaseCreated = $true
    Invoke-AdminSql "revoke connect, temporary on database $Database from public;" | Out-Null
    & (Join-Path $PgBin 'pg_restore.exe') -w --no-owner --no-privileges --role=$AppRole --exit-on-error --single-transaction -h localhost -p $TargetPort -U $AdminUser -d $Database $dumpFile
    if ($LASTEXITCODE -ne 0) { throw 'pg_restore failed.' }
    Invoke-AdminSql 'analyze;' $Database | Out-Null

    Write-Host '4/5 Copying model files, signing keys and the device CA'
    if (Test-Path $filesTarget) {
        $backupFolder = "${filesTarget}_before_$stamp"
        Move-Item -LiteralPath $filesTarget -Destination $backupFolder
        $filesRenamedTo = $backupFolder
    }
    New-Item -ItemType Directory -Force $filesTarget | Out-Null
    foreach ($folder in 'storage', 'keys', 'ca') { Copy-Item -LiteralPath (Join-Path $SourceFiles $folder) -Destination $filesTarget -Recurse }

    Write-Host '5/5 Checking the copy as the application role and saving the connection'
    $adminPassword = $env:PGPASSWORD
    $env:PGPASSWORD = $appPassword
    $after = ConvertTo-CountTable (Invoke-Sql $TargetPort $AppRole $Database $countSql)
    $objectKeys = Invoke-Sql $TargetPort $AppRole $Database 'select file_object_key from model_versions where file_object_key is not null union select package_object_key from model_packages where package_object_key is not null union select object_key from documents where object_key is not null;'
    $env:PGPASSWORD = $adminPassword

    # The source may be in use: rows added between counting and copying are fine, missing ones are not.
    $short = @($before.Keys | Where-Object { -not $after.ContainsKey($_) -or $after[$_] -lt $before[$_] } | Sort-Object)
    $lostFiles = @($objectKeys | Where-Object { $_ -and -not (Test-Path -LiteralPath (Join-Path $filesTarget "storage\$_")) })
    foreach ($name in $short) { Write-Warning "Table ${name}: $($before[$name]) rows in the source, $($after[$name]) in the copy" }
    foreach ($key in $lostFiles) { Write-Warning "File missing: $key" }
    if ($short.Count -gt 0 -or $lostFiles.Count -gt 0) { throw 'The copy is not complete.' }

    $secrets['ConnectionStrings:EdgeAi'] = "Host=localhost;Port=$TargetPort;Database=$Database;Username=$AppRole;Password=$appPassword"
    $secrets['Storage:FileSystem:Root'] = Join-Path $filesTarget 'storage'
    $secrets['Signing:Local:KeyDirectory'] = Join-Path $filesTarget 'keys'
    $secrets['Ca:Local:KeyDirectory'] = Join-Path $filesTarget 'ca'
    New-Item -ItemType Directory -Force (Split-Path $secretsFile) | Out-Null
    [IO.File]::WriteAllText($secretsFile, ($secrets | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
    $done = $true

    $total = ($after.Values | Measure-Object -Sum).Sum
    Write-Host ''
    Write-Host "Done: $($after.Count) tables, $total rows, $(@($objectKeys).Count) files. The API connects to localhost:$TargetPort/$Database from its next start in Development." -ForegroundColor Green
    if ($renamedTo) { Write-Host "Previous database kept as $renamedTo, previous files as $filesRenamedTo." }
}
finally {
    if (-not $done) {
        # Undo only what this run created.
        try {
            if ($databaseCreated) { Invoke-AdminSql "drop database $Database;" | Out-Null }
            if ($renamedTo) { Invoke-AdminSql "alter database $renamedTo rename to $Database;" | Out-Null }
            if ($roleCreated) { Invoke-AdminSql "drop role $AppRole;" | Out-Null }
            if ($filesRenamedTo) {
                if (Test-Path $filesTarget) { Remove-Item -LiteralPath $filesTarget -Recurse -Force }
                Move-Item -LiteralPath $filesRenamedTo -Destination $filesTarget
            }
        }
        catch { Write-Warning "Clean-up was not complete: $_" }
    }
    $env:PGPASSWORD = $previousPassword
    if (Test-Path $dumpFile) { Remove-Item -LiteralPath $dumpFile -Force }
}
