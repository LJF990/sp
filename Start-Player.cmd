@echo off
setlocal
cd /d "%~dp0"
if exist "%~dp0artifacts\player-1215-payload\Player.exe" (
    start "" "%~dp0artifacts\player-1215-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-1214-payload\Player.exe" (
    start "" "%~dp0artifacts\player-1214-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-1213-payload\Player.exe" (
    start "" "%~dp0artifacts\player-1213-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-1212-payload\Player.exe" (
    start "" "%~dp0artifacts\player-1212-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-1211-payload\Player.exe" (
    start "" "%~dp0artifacts\player-1211-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-1210-payload\Player.exe" (
    start "" "%~dp0artifacts\player-1210-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-129-payload\Player.exe" (
    start "" "%~dp0artifacts\player-129-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-128-payload\Player.exe" (
    start "" "%~dp0artifacts\player-128-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-127-payload\Player.exe" (
    start "" "%~dp0artifacts\player-127-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-126-payload\Player.exe" (
    start "" "%~dp0artifacts\player-126-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-125-payload\Player.exe" (
    start "" "%~dp0artifacts\player-125-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-124-payload\Player.exe" (
    start "" "%~dp0artifacts\player-124-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-123-payload\Player.exe" (
    start "" "%~dp0artifacts\player-123-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\player-122-payload\Player.exe" (
    start "" "%~dp0artifacts\player-122-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\account-121-payload\Player.exe" (
    start "" "%~dp0artifacts\account-121-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\account-120-payload\Player.exe" (
    start "" "%~dp0artifacts\account-120-payload\Player.exe"
    exit /b
)
if exist "%~dp0artifacts\windows-installer-payload\Player.exe" (
    start "" "%~dp0artifacts\windows-installer-payload\Player.exe"
    exit /b
)
start "" "%~dp0Player\bin\Release\net8.0-windows10.0.19041.0\Player.exe"
