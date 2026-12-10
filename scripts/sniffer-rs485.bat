@echo off
rem Captura pasiva del bus RS-485 (no transmite nada). Cerrar antes la app y ModScan.
set /p PUERTO=Puerto COM del adaptador [COM11]:
if "%PUERTO%"=="" set PUERTO=COM11
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0sniffer-rs485.ps1" -Puerto %PUERTO%
pause
