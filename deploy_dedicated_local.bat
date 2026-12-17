@echo off
rem Fast solo DS testing: the mod to the local dedicated server and this PC's client under its workshop id
rem (see deploy_dedicated_local.ps1; arguments pass through, e.g. -Restart, -LogLevel 'Error|Warning', -SkipClient)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0deploy_dedicated_local.ps1" %*
