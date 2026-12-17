<#
.SYNOPSIS
  Fast solo DS testing (docs\SE-ModScript-Examples\Data\Scripts\Examples\Fast Solo DS Testing): deploys the mod from
  this repository to a local dedicated server AND to this PC's game client under the mod's workshop id, so the client can
  join the local server without publishing. Only for this PC: anyone else joining downloads the published mod.

.DESCRIPTION
  A local mod (Mods\Automata) on a dedicated server has no workshop id: a client joining the server can't get it, so
  testing on a DS meant publishing and waiting for the server and the client to download it. Instead this script puts
  the repository's files where both already look for the published mod (WorkshopId in src\Automata.Mod\modinfo.sbmi):
    - the server's workshop cache:  <DsRoot>\content\244850\<WorkshopId>
    - the client's workshop cache:  <Steam library>\steamapps\workshop\content\244850\<WorkshopId>
  The world then lists the workshop mod; the server and the client load this build. Steam only replaces the copies
  when a new version is published or the files are verified: with -Start / -Restart, a server that downloads a newer
  published version over this build at start (its log says so) is stopped, deployed to again and started again.

  Steps (each prints its time and how long it took):
    1. Reads the WorkshopId from src\Automata.Mod\modinfo.sbmi.
    2. Stops the running dedicated server when -Restart is given (it reads the mod at world load).
    3. Prepares a clean copy in .deploy\Automata like deploy_local.ps1 (New-DeployStage: the core's scripts under
       Data\Scripts\Automata\Core, no comments, the measurement code kept except with -LogLevel Shipped). Each target:
       deletes what is there (metadata.mod, Steam's own file, is kept), copies from that prepared copy Automata.ini,
       Automata.server.ini, CREDITS.txt, thumb.png, Data, Models, Textures, Audio (not modinfo.sbmi: a published mod
       has none), and sets LogLevel in the deployed inis (like deploy_local.ps1; the repository's ini keeps the
       shipped default).
    4. The server's world (LoadWorld of SpaceEngineers-Dedicated.cfg, or -World): the local "Automata" mod entry is
       replaced by the workshop one (added when missing) in Sandbox_config.sbc, Sandbox.sbc and the cfg's mod list.
       A .bak of each file is kept the first time. -SkipWorld leaves the world as it is.
    4b. mod_version_debug.ps1 -Once: MOD_VERSION_DEBUG (the copies' script fingerprint) written into each copy.
    5. -Start / -Restart: starts the dedicated server (-console -ignorelastsession). Join from the game with
       Join Game > Direct connect 127.0.0.1:27016 (the cfg's ServerPort).

.PARAMETER LogLevel
  The deployed ini's LogLevel: any of Verbose, Info, Debug, Warning, Error, Quiet, separated by | or , (quote it:
  -LogLevel 'Error|Warning'). Default: all levels. 'Shipped' leaves the ini's own value, and removes the measurement
  code like the published mod.

.PARAMETER DsRoot
  The dedicated server's data folder (instance). Default: %APPDATA%\SpaceEngineersDedicated

.PARAMETER DsExe
  The dedicated server's executable (for -Start / -Restart). Default: found from the Steam libraries.

.PARAMETER ClientWorkshop
  The client's workshop content folder for Space Engineers (...\steamapps\workshop\content\244850). Default: found from
  the Steam libraries (the one with Space Engineers installed).

.PARAMETER World
  The server world's folder (default: LoadWorld of the server's cfg).

.PARAMETER SkipClient
  Deploys to the server only (another PC joins, with the published mod or its own copy).

.PARAMETER SkipWorld
  Doesn't touch the world's mod list.

.PARAMETER Start
  Starts the dedicated server after deploying (if it isn't running).

.PARAMETER Restart
  Stops a running dedicated server first, then starts it after deploying.
#>
[CmdletBinding()]
param(
    [string]$LogLevel = 'Verbose|Info|Debug|Warning|Error',
    [string]$DsRoot = (Join-Path $env:APPDATA 'SpaceEngineersDedicated'),
    [string]$DsExe = '',
    [string]$ClientWorkshop = '',
    [string]$World = '',
    [switch]$SkipClient,
    [switch]$SkipWorld,
    [switch]$Start,
    [switch]$Restart
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\deploy_common.ps1"   # New-DeployStage
$AppId = '244850'

# The log level to deploy: names checked, normalised to a|b|c
$shippedLevel = ($LogLevel.Trim() -ieq 'Shipped')
if (-not $shippedLevel)
{
    $validLevels = 'Verbose', 'Info', 'Debug', 'Warning', 'Error', 'Quiet'
    $levels = New-Object System.Collections.Generic.List[string]
    foreach ($part in ($LogLevel -split '[|,;\s]+'))
    {
        if ($part -eq '') { continue }
        $match = $validLevels | Where-Object { $_ -ieq $part }
        if (-not $match) { throw "Unknown log level '$part' (use $($validLevels -join ', '), or 'Shipped')." }
        if (-not $levels.Contains($match)) { $levels.Add($match) }
    }
    if ($levels.Count -eq 0) { throw "No log level given (use $($validLevels -join ', '), or 'Shipped')." }
    $LogLevel = $levels -join '|'
}
$clock = [System.Diagnostics.Stopwatch]::StartNew()
$script:lastStep = 0.0

function Write-Step([string]$Message)
{
    $now = $clock.Elapsed.TotalSeconds
    Write-Host ('[{0:HH:mm:ss.fff}] +{1,6:N2} s  {2}' -f (Get-Date), ($now - $script:lastStep), $Message)
    $script:lastStep = $now
}

# Steam's library folders (the main one first), from the registry and libraryfolders.vdf
function Get-SteamLibraries
{
    $libs = New-Object System.Collections.Generic.List[string]
    $steam = $null
    foreach ($key in 'HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')
    {
        $item = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
        if ($item -and $item.SteamPath) { $steam = $item.SteamPath; break }
        if ($item -and $item.InstallPath) { $steam = $item.InstallPath; break }
    }
    if ($steam)
    {
        $steam = $steam -replace '/', '\'
        $libs.Add($steam)
        $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf)
        {
            foreach ($m in [regex]::Matches([System.IO.File]::ReadAllText($vdf), '"path"\s+"([^"]+)"'))
            {
                $p = $m.Groups[1].Value -replace '\\\\', '\'
                if (-not ($libs | Where-Object { $_ -ieq $p })) { $libs.Add($p) }
            }
        }
    }
    return $libs
}

$repo = $PSScriptRoot
$source = Join-Path $repo 'src\Automata.Mod'
$modinfo = Join-Path $source 'modinfo.sbmi'
if (-not (Test-Path -LiteralPath $modinfo)) { throw "Mod sources not found in '$source' (modinfo.sbmi is missing)." }

# 1. The workshop id
$workshopId = ([xml][System.IO.File]::ReadAllText($modinfo)).MyObjectBuilder_ModInfo.WorkshopId
if (-not $workshopId -or $workshopId -notmatch '^\d+$' -or $workshopId -eq '0') { throw "No WorkshopId in '$modinfo' (publish the mod once first)." }
Write-Step "Fast solo DS deploy: $source as workshop mod $workshopId"

$libraries = Get-SteamLibraries
if (-not $DsExe)
{
    foreach ($lib in $libraries)
    {
        $p = Join-Path $lib 'steamapps\common\SpaceEngineersDedicatedServer\DedicatedServer64\SpaceEngineersDedicated.exe'
        if (Test-Path -LiteralPath $p) { $DsExe = $p; break }
    }
}
if (-not $SkipClient -and -not $ClientWorkshop)
{
    foreach ($lib in $libraries)
    {
        if (Test-Path -LiteralPath (Join-Path $lib 'steamapps\common\SpaceEngineers')) { $ClientWorkshop = Join-Path $lib "steamapps\workshop\content\$AppId"; break }
    }
    if (-not $ClientWorkshop) { throw 'Space Engineers not found in the Steam libraries: give -ClientWorkshop, or -SkipClient.' }
}

# 2. A running server holds the old build: stopped for -Restart
$running = @(Get-Process -Name 'SpaceEngineersDedicated' -ErrorAction SilentlyContinue)
if ($Restart -and $running.Count -gt 0)
{
    foreach ($p in $running)
    {
        $p.CloseMainWindow() | Out-Null
        if (-not $p.WaitForExit(10000)) { $p.Kill(); $p.WaitForExit(10000) | Out-Null }
    }
    Write-Step "Dedicated server stopped ($($running.Count) process(es))"
    $running = @()
}
elseif ($running.Count -gt 0)
{
    Write-Warning 'The dedicated server is running: the new build loads at its next world load (-Restart does it now).'
}

# 3. The copies, from the prepared copy in .deploy\Automata (the core included; the measurement code kept, except for
# the shipped log level)
New-DeployStage -KeepPerf:(-not $shippedLevel)
Write-Step "Prepared in $($script:StageDir)"

function Deploy-To([string]$Target, [string]$Label)
{
    $metadata = $null
    $metaPath = Join-Path $Target 'metadata.mod'
    if (Test-Path -LiteralPath $metaPath) { $metadata = [System.IO.File]::ReadAllBytes($metaPath) }   # Steam's: kept
    if (Test-Path -LiteralPath $Target)
    {
        for ($attempt = 1; $attempt -le 5; $attempt++)
        {
            try
            {
                Get-ChildItem -LiteralPath $Target -Force | Remove-Item -Recurse -Force -ErrorAction Stop
                break
            }
            catch
            {
                if ($attempt -eq 5) { throw "Could not empty '$Target' (is the game or the server using it?): $($_.Exception.Message)" }
                Start-Sleep -Milliseconds 500
            }
        }
    }
    New-Item -ItemType Directory -Path $Target -Force | Out-Null
    if ($metadata) { [System.IO.File]::WriteAllBytes($metaPath, $metadata) }
    foreach ($name in 'Automata.ini', 'Automata.server.ini', 'CREDITS.txt', 'thumb.png')
    {
        $path = Join-Path $script:StageDir $name
        if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $Target -Force }
    }
    foreach ($name in 'Data', 'Models', 'Textures', 'Audio')
    {
        $path = Join-Path $script:StageDir $name
        if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $Target -Recurse -Force }
    }
    foreach ($iniName in 'Automata.ini', 'Automata.server.ini')   # the server reads Automata.server.ini
    {
        $deployedIni = Join-Path $Target $iniName
        if ($shippedLevel -or -not (Test-Path -LiteralPath $deployedIni)) { continue }
        $iniBytes = [System.IO.File]::ReadAllBytes($deployedIni)
        $iniBom = ($iniBytes.Length -ge 3 -and $iniBytes[0] -eq 0xEF -and $iniBytes[1] -eq 0xBB -and $iniBytes[2] -eq 0xBF)
        $iniText = [System.IO.File]::ReadAllText($deployedIni)
        if ([regex]::IsMatch($iniText, '(?m)^LogLevel='))
        {
            $patched = [regex]::Replace($iniText, '(?m)^LogLevel=.*?(\r?)$', ('LogLevel=' + $LogLevel + '$1'))
            [System.IO.File]::WriteAllText($deployedIni, $patched, (New-Object System.Text.UTF8Encoding($iniBom)))
        }
        else { Write-Warning "LogLevel not found in $Label's ${iniName}: log levels left as shipped" }
    }
    $files = @(Get-ChildItem -LiteralPath $Target -Recurse -File)
    Write-Step ('{0}: {1} files ({2:N1} MB) in {3}' -f $Label, $files.Count, (($files | Measure-Object -Property Length -Sum).Sum / 1MB), $Target)
}

Deploy-To (Join-Path $DsRoot "content\$AppId\$workshopId") 'Server'
if (-not $SkipClient) { Deploy-To (Join-Path $ClientWorkshop $workshopId) 'Client' }
# MOD_VERSION_DEBUG: the copies' fingerprint (announced in the chat after load in debug mode)
function Write-ModVersion
{
    $versionScript = Join-Path $repo 'mod_version_debug.ps1'
    if (-not (Test-Path -LiteralPath $versionScript)) { Write-Warning 'mod_version_debug.ps1 not found: MOD_VERSION_DEBUG not written'; return }
    $a = @{ Once = $true; DsRoot = $DsRoot }
    if ($SkipClient) { $a.SkipClient = $true } else { $a.ClientWorkshop = $ClientWorkshop }
    & $versionScript @a
}
Write-ModVersion
if (-not $shippedLevel) { Write-Step "Deployed ini: LogLevel=$LogLevel (the repository's stays as shipped)" }
$localCopy = Join-Path $DsRoot 'Mods\Automata'
if (Test-Path -LiteralPath $localCopy) { Write-Warning "A local copy is still in '$localCopy' (old deploy): the world uses the workshop entry now; delete it if nothing else uses it." }

# 4. The world lists the workshop mod, not the local one
function Save-Xml([xml]$Doc, [string]$Path)
{
    if (-not (Test-Path -LiteralPath ($Path + '.bak'))) { Copy-Item -LiteralPath $Path -Destination ($Path + '.bak') }
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.Indent = $true
    $settings.Encoding = New-Object System.Text.UTF8Encoding($true)
    $writer = [System.Xml.XmlWriter]::Create($Path, $settings)
    try { $Doc.Save($writer) } finally { $writer.Close() }
}

# The <Mods> list of a world file: the local Automata entry goes, the workshop one is there once. True when changed.
function Update-ModList([string]$Path)
{
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    $doc = New-Object System.Xml.XmlDocument
    $doc.PreserveWhitespace = $false
    $doc.Load($Path)
    $mods = $doc.SelectSingleNode('/*/Mods')
    if ($mods -eq $null)
    {
        $mods = $doc.CreateElement('Mods')
        $doc.DocumentElement.AppendChild($mods) | Out-Null
    }
    $changed = $false
    $hasWorkshop = $false
    foreach ($item in @($mods.SelectNodes('ModItem')))
    {
        $id = $item.SelectSingleNode('PublishedFileId')
        $name = $item.SelectSingleNode('Name')
        $idText = if ($id -ne $null) { $id.InnerText } else { '0' }
        $nameText = if ($name -ne $null) { $name.InnerText } else { '' }
        if ($idText -eq $workshopId)
        {
            if ($hasWorkshop) { $mods.RemoveChild($item) | Out-Null; $changed = $true }   # (twice)
            $hasWorkshop = $true
        }
        elseif ($nameText -ieq 'Automata' -or $item.GetAttribute('FriendlyName') -ieq 'Automata')
        {
            # The local copy, or Automata under another workshop id (an older publish): both would load
            if ($idText -ne '0') { Write-Warning "$(Split-Path $Path -Leaf): Automata listed as workshop mod $idText too: removed (it would load twice)" }
            $mods.RemoveChild($item) | Out-Null
            $changed = $true
        }
    }
    if (-not $hasWorkshop)
    {
        $item = $doc.CreateElement('ModItem')
        $item.SetAttribute('FriendlyName', 'Automata')
        $fields = [ordered]@{ Name = "$workshopId.sbm"; PublishedFileId = $workshopId; PublishedServiceName = 'Steam'; IsDependency = 'false' }
        foreach ($key in $fields.Keys)
        {
            $e = $doc.CreateElement($key)
            $e.InnerText = $fields[$key]
            $item.AppendChild($e) | Out-Null
        }
        $mods.AppendChild($item) | Out-Null
        $changed = $true
    }
    if ($changed) { Save-Xml $doc $Path }
    return $changed
}

if (-not $SkipWorld)
{
    $cfgPath = Join-Path $DsRoot 'SpaceEngineers-Dedicated.cfg'
    $cfg = $null
    if (Test-Path -LiteralPath $cfgPath)
    {
        $cfg = New-Object System.Xml.XmlDocument
        $cfg.Load($cfgPath)
        if (-not $World)
        {
            $load = $cfg.SelectSingleNode('/*/LoadWorld')
            if ($load -ne $null -and $load.InnerText) { $World = $load.InnerText }
        }
    }
    if (-not $World -or -not (Test-Path -LiteralPath $World))
    {
        Write-Warning "No server world found (cfg LoadWorld: '$World'): add workshop mod $workshopId to the world yourself, or give -World."
    }
    else
    {
        $changedFiles = New-Object System.Collections.Generic.List[string]
        foreach ($file in 'Sandbox_config.sbc', 'Sandbox.sbc')
        {
            if (Update-ModList (Join-Path $World $file)) { $changedFiles.Add($file) }
        }
        # The cfg's own mod list (the server downloads / loads these)
        if ($cfg -ne $null)
        {
            $cfgMods = $cfg.SelectSingleNode('/*/Mods')
            if ($cfgMods -eq $null) { $cfgMods = $cfg.CreateElement('Mods'); $cfg.DocumentElement.AppendChild($cfgMods) | Out-Null }
            $listed = @($cfgMods.SelectNodes('unsignedLong') | Where-Object { $_.InnerText -eq $workshopId }).Count -gt 0
            if (-not $listed)
            {
                $e = $cfg.CreateElement('unsignedLong')
                $e.InnerText = $workshopId
                $cfgMods.AppendChild($e) | Out-Null
                Save-Xml $cfg $cfgPath
                $changedFiles.Add('SpaceEngineers-Dedicated.cfg')
            }
        }
        if ($changedFiles.Count -gt 0) { Write-Step "World '$World': workshop mod $workshopId listed ($($changedFiles -join ', '); .bak kept)" }
        else { Write-Step "World '$World': already lists workshop mod $workshopId" }
    }
}

# 5. The server
# The new server log (after 'since'): 'downloaded' when it fetched the mod from the workshop (over this build), 'kept'
# when it found it up to date without a download, 'exited' / 'timeout' otherwise
function Watch-ServerModFetch([datetime]$Since, $Process)
{
    $deadline = (Get-Date).AddSeconds(120)
    $log = $null
    while ((Get-Date) -lt $deadline)
    {
        if ($Process.HasExited) { return 'exited' }
        if (-not $log)
        {
            $log = Get-ChildItem -LiteralPath $DsRoot -Filter 'SpaceEngineersDedicated_*.log' -ErrorAction SilentlyContinue |
                   Where-Object { $_.CreationTime -ge $Since.AddSeconds(-2) } | Sort-Object CreationTime -Descending | Select-Object -First 1
        }
        if ($log)
        {
            $text = ''
            try
            {
                $fs = New-Object System.IO.FileStream($log.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
                try { $text = (New-Object System.IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Close() }
            }
            catch { }
            if ($text -match ('Workshop item with id ' + $workshopId + ' download finished')) { return 'downloaded' }
            if ($text -match ('Up to date mod: Id = ' + $workshopId)) { return 'kept' }
        }
        Start-Sleep -Milliseconds 500
    }
    return 'timeout'
}

if ($Start -or $Restart)
{
    if ($running.Count -gt 0) { Write-Step 'Dedicated server already running: not started again' }
    elseif (-not $DsExe -or -not (Test-Path -LiteralPath $DsExe)) { Write-Warning 'SpaceEngineersDedicated.exe not found: give -DsExe.' }
    else
    {
        $dsArgs = @('-console', '-ignorelastsession')
        if ($DsRoot -ne (Join-Path $env:APPDATA 'SpaceEngineersDedicated')) { $dsArgs += @('-path', ('"' + $DsRoot + '"')) }
        # A version published since the server last fetched the mod: at start it downloads it over this build (the log
        # says "Workshop item with id ... download finished") before compiling. Watched for: stopped, deployed again,
        # started again (Steam's record is current then, so it doesn't download it a second time)
        for ($round = 1; $round -le 2; $round++)
        {
            $started = Get-Date
            $ds = Start-Process -FilePath $DsExe -ArgumentList $dsArgs -WorkingDirectory (Split-Path $DsExe) -PassThru
            if ($round -eq 2) { break }
            $verdict = Watch-ServerModFetch $started $ds
            if ($verdict -ne 'downloaded') { if ($verdict -eq 'timeout') { Write-Warning 'Could not tell from the server log whether it kept this build (no mod line within 120 s).' }; break }
            Write-Warning "The server downloaded the published mod $workshopId over this build: stopping it, deploying again, starting again"
            $ds.CloseMainWindow() | Out-Null
            if (-not $ds.WaitForExit(15000)) { $ds.Kill(); $ds.WaitForExit(10000) | Out-Null }
            Deploy-To (Join-Path $DsRoot "content\$AppId\$workshopId") 'Server'
            if (-not $SkipClient) { Deploy-To (Join-Path $ClientWorkshop $workshopId) 'Client' }
            Write-ModVersion
        }
        $port = '27016'
        if ($cfg -ne $null) { $sp = $cfg.SelectSingleNode('/*/ServerPort'); if ($sp -ne $null -and $sp.InnerText) { $port = $sp.InnerText } }
        Write-Step "Dedicated server started: join with Direct connect 127.0.0.1:$port"
    }
}
Write-Host ('[{0:HH:mm:ss.fff}] Done in {1:N2} s' -f (Get-Date), $clock.Elapsed.TotalSeconds)
