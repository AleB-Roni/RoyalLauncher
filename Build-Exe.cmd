@echo off
rem Baut die EXE lokal nach dist\
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build\Build-Exe.ps1" -IncludeModules %*
pause
