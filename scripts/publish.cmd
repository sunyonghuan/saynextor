@echo off
setlocal
if /i "%~1"=="--help" goto help
if "%~1"=="/?" goto help
powershell.exe -NoLogo -NoProfile -File "%~dp0publish.ps1" %*
exit /b %errorlevel%
:help
powershell.exe -NoLogo -NoProfile -File "%~dp0publish.ps1" -Help
exit /b %errorlevel%
