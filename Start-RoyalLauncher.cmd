@echo off
rem Startet RoyalLauncher direkt aus dem Quellcode (ohne EXE)
start "" powershell.exe -STA -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "%~dp0src\RoyalLauncher.ps1" %*
