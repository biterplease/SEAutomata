$targetDir = "C:\Steam\steamapps\common\SpaceEngineers\Bin64"
$command = ".\SEWorkshopTool.exe"
$arguments = @("push", "--dry-run", "--mods", "Automata")

# Method B: Using Push/Pop Location (Keeps session context)
Push-Location $targetDir
try {
    & $command $arguments
} finally {
    Pop-Location
}
