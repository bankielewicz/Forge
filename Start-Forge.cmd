@echo off
where pwsh >/dev/null 2>&1
if errorlevel 1 (
  echo Forge needs PowerShell 7. Install it with this command, then start Forge again:
  echo   winget install --id Microsoft.PowerShell -e --source winget
  pause
  exit /b 1
)
pwsh -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0Forge.ps1" %*
