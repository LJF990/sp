@echo off
setlocal
cd /d "%~dp0"
if exist "%~dp0artifacts\windows-installer-payload\Player.exe" (
    start "" "%~dp0artifacts\windows-installer-payload\Player.exe"
    exit /b
)
start "" "%~dp0Player\bin\Release\net8.0-windows\Player.exe"
