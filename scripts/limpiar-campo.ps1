# Deja el ejecutable de campo como recien instalado: mata procesos
# colgados y borra la base de datos local + el cache de WebView2/logs.
# Pensado para dos casos reales en campo:
# - Instalar una version nueva en una notebook que ya tenia otra corriendo
#   (quedan procesos viejos sosteniendo el puerto 5136 -- ver src-tauri/
#   src/lib.rs, que ahora tambien se autolimpia solo al arrancar, pero este
#   script sirve para forzarlo a mano o limpiar ANTES de instalar).
# - Resetear datos de prueba viejos (puerto serial/NSM/contrasena UTD
#   quedan cacheados en modbus_scada.db).
#
# OJO, el motivo de que esto exista como script aparte: modbus_scada.db
# vive junto al .exe instalado, en
#   %LOCALAPPDATA%\<nombre de la app>\
# (p.ej. "Interrogador portátil"), NO en
#   %LOCALAPPDATA%\<identifier>\
# (mx.ich.modbusscada.campo) -- esa segunda carpeta solo tiene el cache de
# WebView2 y los logs (ver tauri_plugin_log en lib.rs). Borrar solo esa
# ultima a mano (como se probo una vez en campo) NO toca la base de datos
# real -- por eso el problema seguia igual despues de borrarla.

$ErrorActionPreference = "Stop"

Write-Host "Cerrando procesos del Interrogador portátil (si estan corriendo)..."
Get-Process -Name "app", "modbus-scada-api", "ModbusScada.Api" -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

# Nombres conocidos de instalaciones -- el actual y el anterior a la vez,
# por si una notebook de campo todavia tiene las dos instaladas en
# paralelo (justo el caso que reporto el problema original).
$nombresInstalados = @("Interrogador portátil", "ModbusScadaCampo")

foreach ($nombre in $nombresInstalados) {
    $carpeta = Join-Path $env:LOCALAPPDATA $nombre
    if (-not (Test-Path $carpeta)) {
        continue
    }

    $dbs = Get-ChildItem $carpeta -Filter "modbus_scada.db*" -ErrorAction SilentlyContinue
    if ($dbs) {
        Write-Host "Borrando base de datos de '$nombre'..."
        $dbs | Remove-Item -Force
    }
}

$identifier = "mx.ich.modbusscada.campo"
$carpetaIdentifier = Join-Path $env:LOCALAPPDATA $identifier
if (Test-Path $carpetaIdentifier) {
    Write-Host "Borrando cache de WebView2 y logs ($identifier)..."
    Remove-Item $carpetaIdentifier -Recurse -Force
}

Write-Host "Listo. La proxima vez que abras la app arranca con el dispositivo de ejemplo (sin NSM, sin puerto serial configurado)." -ForegroundColor Green
Write-Host "Si ademas queres quitar del todo una version vieja, desinstalala desde 'Agregar o quitar programas' en vez de borrar su carpeta a mano." -ForegroundColor Yellow
