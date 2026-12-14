@echo off
rem Update signing tool. See the header of release-sign.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0release-sign.ps1" %*
pause
