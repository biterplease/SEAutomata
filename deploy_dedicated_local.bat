@echo off
rmdir /S /Q "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata" 2>NUL
mkdir "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata" 2>NUL
mkdir "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\Data" 2>NUL

xcopy "%~dp0src\Automata.Mod\modinfo.sbmi" "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\" /Y /Q 2>NUL
xcopy "%~dp0src\Automata.Mod\Automata.ini" "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\" /Y /Q 2>NUL
xcopy "%~dp0src\Automata.Mod\Data" "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\Data\" /S /Y /Q 2>NUL
rem The core (src\Automata): its scripts go under Data\Scripts\Automata\Core, without its own math / collections (as deploy_common.ps1)
robocopy "%~dp0src\Automata" "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\Data\Scripts\Automata\Core" *.cs /S /XD Geometry Collections Threading obj bin /NFL /NDL /NJH /NJS /NP >NUL
if errorlevel 8 exit /b 1
exit /b 0
