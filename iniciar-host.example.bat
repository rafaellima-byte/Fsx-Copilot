@echo off
chcp 65001 >nul
title FSX CoPilot v4 - Host (Piloto 1)

:: Copie este arquivo para iniciar-host.local.bat (ignorado pelo .gitignore) e ajuste como preferir
set "ROOM=FSX01"
set "CALLSIGN=Piloto1"

echo Iniciando Servidor FSX CoPilot v4...
start "FSX CoPilot Server v4" cmd /k "cd /d "%~dp0server" && node server.js"

timeout /t 2 /nobreak >nul
start "" "http://localhost:3100"

set "EXE_PATH=%~dp0bridge\bin\Release\net48\FsxCoPilotBridge.exe"
if not exist "%EXE_PATH%" (
    echo [ERRO] FsxCoPilotBridge.exe nao encontrado.
    echo Compile antes em bridge\ com: dotnet build -c Release
    pause
    exit /b 1
)

echo Conectando Bridge local (F9 abre/recolhe o HUD sobre o FSX)...
"%EXE_PATH%" --server ws://localhost:3100/ws --room %ROOM% --name %CALLSIGN%
pause
