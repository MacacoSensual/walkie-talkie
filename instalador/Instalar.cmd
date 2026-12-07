@echo off
chcp 65001 >nul
title Instalar Walkie-Talkie
set "DEST=%LOCALAPPDATA%\Programs\WalkieTalkie"

echo A instalar o Walkie-Talkie em "%DEST%" ...
taskkill /im WalkieTalkie.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul
if not exist "%DEST%" mkdir "%DEST%"
copy /y "%~dp0WalkieTalkie.exe" "%DEST%\WalkieTalkie.exe" >nul
if errorlevel 1 (
  echo ERRO: nao foi possivel copiar o ficheiro.
  pause
  exit /b 1
)

echo.
echo A abrir a firewall do Windows para a rede local (o Windows vai pedir confirmacao)...
powershell -NoProfile -Command "Start-Process cmd -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList '/c netsh advfirewall firewall delete rule name=WalkieTalkie >nul & netsh advfirewall firewall add rule name=WalkieTalkie dir=in action=allow program=\"%DEST%\WalkieTalkie.exe\" protocol=UDP localport=50505 remoteip=localsubnet profile=any'"

start "" "%DEST%\WalkieTalkie.exe"
echo.
echo Feito! O icone do Walkie-Talkie esta junto ao relogio.
echo Mantem F9 carregado para falar. Arranca sozinho quando o Windows inicia.
echo.
pause
