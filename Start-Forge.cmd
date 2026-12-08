@echo off
pwsh -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0Forge.ps1" %*
