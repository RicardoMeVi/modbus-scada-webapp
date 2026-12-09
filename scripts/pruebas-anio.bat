@echo off
rem Bateria de pruebas para cambiar el Ano de la UTD. Cerrar antes la app y ModScan.
set /p PUERTO=Puerto COM [COM11]:
if "%PUERTO%"=="" set PUERTO=COM11
set /p ANIO=Ano objetivo de prueba [2025]:
if "%ANIO%"=="" set ANIO=2025
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0pruebas-anio.ps1" -Puerto %PUERTO% -AnioObjetivo %ANIO%
pause
