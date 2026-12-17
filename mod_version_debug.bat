@echo off
rem Watches the deployed copies of the mod (server, client) and writes MOD_VERSION_DEBUG into them on each change
rem (see mod_version_debug.ps1; arguments pass through, e.g. -Once, -SkipClient)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0mod_version_debug.ps1" %*
