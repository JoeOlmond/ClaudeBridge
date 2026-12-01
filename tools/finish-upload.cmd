@echo off
rem Runs finish-upload.ps1 without changing the systems PowerShell execution policy.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0finish-upload.ps1"
pause
