@echo off
rmdir /S /Q "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata" 2>NUL
mkdir "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata" 2>NUL
mkdir "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\Data" 2>NUL

xcopy "%~dp0src\Automata.Mod\modinfo.sbmi" "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\" /Y /Q 2>NUL
xcopy "%~dp0src\Automata.Mod\Automata.ini" "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\" /Y /Q 2>NUL
xcopy "%~dp0src\Automata.Mod\Data" "C:\Users\dangu\AppData\Roaming\SpaceEngineersDedicated\Mods\Automata\Data\" /S /Y /Q 2>NUL