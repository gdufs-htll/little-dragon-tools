@echo off
setlocal
set "widget=%~dp0plugins\dragon-girl-widget\bin\LittleDragonWidget.exe"
if not exist "%widget%" (
    echo Download the Windows x64 release archive, or run Build.ps1 from the source directory.
    pause
    exit /b 1
)
start "" "%widget%"
