<#
.SYNOPSIS
  Watches the dedicated server's (and this PC's client's) deployed copy of the mod and, whenever its scripts change,
  writes their fingerprint into the copy as AutomataSession.MOD_VERSION_DEBUG. In debug mode (the server's LogLevel
  includes Debug) the mod announces it in the chat after load: which build the server and the client really compiled.

.DESCRIPTION
  The deployed copies sit under the mod's workshop id (see deploy_dedicated_local.ps1), where Steam can replace them
  with the published version (a server start after a publish did, and the test ran the published build unnoticed).
  The value written: "<fingerprint> <time> <n> files, <branch>@<commit> - repo build" when the copy's scripts are the
  repository's last prepared ones (.deploy\Automata: the mod's and the core's scripts as deployed, see New-DeployStage
  in deploy_common.ps1), "... - NOT the repository's scripts" otherwise (Steam's published copy, an older deploy).

  The fingerprint: SHA-1 of every Data\Scripts\**\*.cs of the copy (relative path + bytes; the generated file left out),
  first 8 hex digits. The file written: Data\Scripts\Automata\AutomataSession.ModVersion.cs (the repository's copy
  stays unset). A copy is read at world load: restart the server after a change, as usual.

  Default: watches until Ctrl+C (checks every -IntervalSeconds; a change is written once the files are quiet).
  -Once: checks / writes once and exits (deploy_dedicated_local.ps1 runs it that way after deploying).

.PARAMETER DsRoot
  The dedicated server's data folder (instance). Default: %APPDATA%\SpaceEngineersDedicated

.PARAMETER ClientWorkshop
  The client's workshop content folder for Space Engineers (...\steamapps\workshop\content\244850). Default: found from
  the Steam libraries.

.PARAMETER SkipClient
  The server's copy only.

.PARAMETER Once
  One check, then exit.

.PARAMETER IntervalSeconds
  Watch mode: seconds between checks. Default 2.
#>
[CmdletBinding()]
param(
    [string]$DsRoot = (Join-Path $env:APPDATA 'SpaceEngineersDedicated'),
    [string]$ClientWorkshop = '',
    [switch]$SkipClient,
    [switch]$Once,
    [double]$IntervalSeconds = 2
)

$ErrorActionPreference = 'Stop'
$AppId = '244850'
$GeneratedRel = 'Data\Scripts\Automata\AutomataSession.ModVersion.cs'

function Write-Step([string]$Message) { Write-Host ('[{0:HH:mm:ss}] {1}' -f (Get-Date), $Message) }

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
$prepared = Join-Path $repo '.deploy\Automata'   # the scripts as deployed (New-DeployStage): what a copy is compared with
$modinfo = Join-Path $source 'modinfo.sbmi'
if (-not (Test-Path -LiteralPath $modinfo)) { throw "Mod sources not found in '$source' (modinfo.sbmi is missing)." }
$workshopId = ([xml][System.IO.File]::ReadAllText($modinfo)).MyObjectBuilder_ModInfo.WorkshopId
if (-not $workshopId -or $workshopId -notmatch '^\d+$' -or $workshopId -eq '0') { throw "No WorkshopId in '$modinfo'." }

$targets = New-Object System.Collections.Generic.List[object]
$targets.Add([pscustomobject]@{ Label = 'Server'; Root = (Join-Path $DsRoot "content\$AppId\$workshopId"); Signature = $null; Written = $null })
if (-not $SkipClient)
{
    if (-not $ClientWorkshop)
    {
        foreach ($lib in Get-SteamLibraries)
        {
            if (Test-Path -LiteralPath (Join-Path $lib 'steamapps\common\SpaceEngineers')) { $ClientWorkshop = Join-Path $lib "steamapps\workshop\content\$AppId"; break }
        }
    }
    if ($ClientWorkshop) { $targets.Add([pscustomobject]@{ Label = 'Client'; Root = (Join-Path $ClientWorkshop $workshopId); Signature = $null; Written = $null }) }
    else { Write-Warning 'Space Engineers not found in the Steam libraries: the client copy is not watched (give -ClientWorkshop).' }
}

# The scripts of a copy (the generated file left out), sorted by relative path
function Get-Scripts([string]$Root)
{
    $dir = Join-Path $Root 'Data\Scripts'
    if (-not (Test-Path -LiteralPath $dir)) { return @() }
    $prefix = $Root.TrimEnd('\').Length + 1
    $list = foreach ($f in Get-ChildItem -LiteralPath $dir -Recurse -File -Filter '*.cs' -ErrorAction SilentlyContinue)
    {
        $rel = $f.FullName.Substring($prefix)
        if ($rel -ieq $GeneratedRel) { continue }
        [pscustomobject]@{ Rel = $rel.ToLowerInvariant(); File = $f }
    }
    return @($list | Sort-Object Rel)
}

# Cheap: count, total size, newest write (a change shows here before anything is hashed)
function Get-Signature([string]$Root)
{
    $s = Get-Scripts $Root
    if ($s.Count -eq 0) { return 'none' }
    $size = 0L; $newest = 0L
    foreach ($x in $s) { $size += $x.File.Length; if ($x.File.LastWriteTimeUtc.Ticks -gt $newest) { $newest = $x.File.LastWriteTimeUtc.Ticks } }
    return '{0}|{1}|{2}' -f $s.Count, $size, $newest
}

function Get-Fingerprint([string]$Root)
{
    $s = Get-Scripts $Root
    $sha = [System.Security.Cryptography.SHA1]::Create()
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $newest = [datetime]::MinValue
    foreach ($x in $s)
    {
        $name = $utf8.GetBytes($x.Rel + "`n")
        $sha.TransformBlock($name, 0, $name.Length, $null, 0) | Out-Null
        $bytes = [System.IO.File]::ReadAllBytes($x.File.FullName)
        $sha.TransformBlock($bytes, 0, $bytes.Length, $null, 0) | Out-Null
        if ($x.File.LastWriteTime -gt $newest) { $newest = $x.File.LastWriteTime }
    }
    $sha.TransformFinalBlock((New-Object byte[] 0), 0, 0) | Out-Null
    $hash = (($sha.Hash | ForEach-Object { $_.ToString('x2') }) -join '').Substring(0, 8)
    return [pscustomobject]@{ Hash = $hash; Count = $s.Count; Newest = $newest }
}

# branch@commit of the repository (read from .git; '+' when the working tree differs is not checked)
function Get-GitLabel
{
    $git = Join-Path $repo '.git'
    $headPath = Join-Path $git 'HEAD'
    if (-not (Test-Path -LiteralPath $headPath)) { return 'no git' }
    $head = ([System.IO.File]::ReadAllText($headPath)).Trim()
    if ($head -notmatch '^ref: (.+)$') { return 'detached@' + $head.Substring(0, [Math]::Min(7, $head.Length)) }
    $ref = $Matches[1]
    $branch = $ref -replace '^refs/heads/', ''
    $commit = ''
    $refPath = Join-Path $git ($ref -replace '/', '\')
    if (Test-Path -LiteralPath $refPath) { $commit = ([System.IO.File]::ReadAllText($refPath)).Trim() }
    else
    {
        $packed = Join-Path $git 'packed-refs'
        if (Test-Path -LiteralPath $packed)
        {
            $m = [regex]::Match([System.IO.File]::ReadAllText($packed), '(?m)^([0-9a-f]{40}) ' + [regex]::Escape($ref) + '\s*$')
            if ($m.Success) { $commit = $m.Groups[1].Value }
        }
    }
    if ($commit.Length -ge 7) { $commit = $commit.Substring(0, 7) } else { $commit = '?' }
    return "$branch@$commit"
}

# The fingerprint the copy's generated file holds now ('' when unset / missing)
function Get-WrittenHash([string]$Root)
{
    $path = Join-Path $Root $GeneratedRel
    if (-not (Test-Path -LiteralPath $path)) { return '' }
    $m = [regex]::Match([System.IO.File]::ReadAllText($path), 'MOD_VERSION_DEBUG = "([0-9a-f]{8})')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Write-Version($Target)
{
    $fp = Get-Fingerprint $Target.Root
    if ($fp.Count -eq 0) { Write-Warning "$($Target.Label): no scripts in '$($Target.Root)'"; return }
    $repoFp = Get-Fingerprint $prepared
    $origin = if ($repoFp.Count -gt 0 -and $repoFp.Hash -eq $fp.Hash) { 'repo build' } else { "NOT the repository's scripts (repo $($repoFp.Hash))" }
    $value = '{0} {1:yyyy-MM-dd HH:mm:ss} {2} files, {3} - {4}' -f $fp.Hash, $fp.Newest, $fp.Count, (Get-GitLabel), $origin
    $value = $value.Replace('\', '\\').Replace('"', '\"')
    $text = @(
        '// Written by mod_version_debug.ps1 into the dedicated server''s / client''s deployed copy of the mod (a fingerprint of its'
        '// scripts, when they changed). This repository''s copy stays unset: "" = not deployed by the script (a published build).'
        'namespace Automata'
        '{'
        '    public partial class AutomataSession'
        '    {'
        "        internal const string MOD_VERSION_DEBUG = `"$value`";"
        '    }'
        '}'
        ''
    ) -join "`r`n"
    $path = Join-Path $Target.Root $GeneratedRel
    for ($attempt = 1; $attempt -le 5; $attempt++)
    {
        try { [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false))); break }
        catch { if ($attempt -eq 5) { throw }; Start-Sleep -Milliseconds 300 }
    }
    $Target.Written = $fp.Hash
    Write-Step "$($Target.Label): MOD_VERSION_DEBUG = $value"
}

# One check of a copy: written when its fingerprint isn't the one its generated file holds
function Update-Target($Target, [bool]$Force)
{
    if (-not (Test-Path -LiteralPath (Join-Path $Target.Root 'Data\Scripts'))) { return }
    $fp = Get-Fingerprint $Target.Root
    if ($Force -or (Get-WrittenHash $Target.Root) -ne $fp.Hash) { Write-Version $Target }
    else { $Target.Written = $fp.Hash; if ($Once) { Write-Step "$($Target.Label): up to date ($($fp.Hash))" } }
}

foreach ($t in $targets)
{
    if (-not (Test-Path -LiteralPath $t.Root)) { Write-Warning "$($t.Label): '$($t.Root)' not found (deploy first)"; continue }
    Update-Target $t $false
    $t.Signature = Get-Signature $t.Root
}
if ($Once) { return }

Write-Step ('Watching {0} (Ctrl+C to stop)' -f (($targets | ForEach-Object { $_.Label }) -join ' and '))
$interval = [int]([Math]::Max(0.5, $IntervalSeconds) * 1000)
while ($true)
{
    Start-Sleep -Milliseconds $interval
    foreach ($t in $targets)
    {
        try
        {
            if (-not (Test-Path -LiteralPath $t.Root)) { $t.Signature = $null; continue }
            $sig = Get-Signature $t.Root
            if ($sig -ne $t.Signature)
            {
                # Changing (a deploy or Steam writing): written once it is quiet for one interval
                do { $t.Signature = $sig; Start-Sleep -Milliseconds $interval; $sig = Get-Signature $t.Root } while ($sig -ne $t.Signature)
                Write-Step "$($t.Label): scripts changed"
                Update-Target $t $false
            }
            elseif ($t.Written -and (Get-WrittenHash $t.Root) -ne $t.Written)
            {
                # Only the generated file changed (replaced by the repository's / a published copy): written again
                Update-Target $t $true
            }
        }
        catch { Write-Warning "$($t.Label): $($_.Exception.Message)" }
    }
}
