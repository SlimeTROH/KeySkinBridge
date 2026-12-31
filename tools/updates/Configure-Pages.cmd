@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Configure.ps1" -Mode Pages
if errorlevel 1 echo Configuration did not finish.
pause
