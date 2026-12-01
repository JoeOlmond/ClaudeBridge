@echo off
rem Runs prepare-upload.ps1 without changing the systems PowerShell execution policy.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0prepare-upload.ps1"
pause
