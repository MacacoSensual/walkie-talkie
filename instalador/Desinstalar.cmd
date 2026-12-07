@echo off
chcp 65001 >nul
title Desinstalar Walkie-Talkie
set "DEST=%LOCALAPPDATA%\Programs\WalkieTalkie"
taskkill /im WalkieTalkie.exe /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v WalkieTalkie /f >nul 2>&1
timeout /t 1 /nobreak >nul
rmdir /s /q "%DEST%" 2>nul
rmdir /s /q "%APPDATA%\WalkieTalkie" 2>nul
powershell -NoProfile -Command "Start-Process netsh -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList 'advfirewall firewall delete rule name=WalkieTalkie'"
echo Walkie-Talkie removido.
pause
