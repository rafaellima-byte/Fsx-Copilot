@echo off
chcp 65001 >nul
title FSX CoPilot v4 - Copiloto

:: ============================================================================
:: EXEMPLO PARA GITHUB:
:: 1. Renomeie ou copie este arquivo para iniciar-copiloto.local.bat
:: 2. Troque SEU-IP-AQUI pelo IP do Host (Radmin VPN, ZeroTier ou LAN)
:: ============================================================================
set "HOST_IP=SEU-IP-AQUI"
set "ROOM=FSX01"
set "CALLSIGN=Copiloto"

if "%HOST_IP%"=="SEU-IP-AQUI" (
    echo [CONFIG] Informe o IP do Host na rede local, Radmin VPN ou ZeroTier.
    set /p HOST_IP=IP do Host: 
)

set "EXE_PATH=%~dp0FsxCoPilotBridge.exe"
if not exist "%EXE_PATH%" set "EXE_PATH=%~dp0net48\FsxCoPilotBridge.exe"
if not exist "%EXE_PATH%" set "EXE_PATH=%~dp0bridge\bin\Release\net48\FsxCoPilotBridge.exe"

if not exist "%EXE_PATH%" (
    echo [ERRO] FsxCoPilotBridge.exe nao encontrado nesta pasta nem em net48\.
    pause
    exit /b 1
)

echo.
echo Iniciando FSX CoPilot Bridge v4...
echo Servidor : ws://%HOST_IP%:3100/ws
echo Sala     : %ROOM%
echo Callsign : %CALLSIGN%
echo Painel   : http://%HOST_IP%:3100
echo Atalho   : F9 abre/recolhe o HUD flutuante dentro do simulador
echo.

"%EXE_PATH%" --server ws://%HOST_IP%:3100/ws --room %ROOM% --name %CALLSIGN%

echo.
echo O Bridge foi encerrado.
pause
