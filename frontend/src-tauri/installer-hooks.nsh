; Se corre automáticamente al instalar (NSIS_HOOK_PREINSTALL), sin que el
; técnico tenga que acordarse de correr nada a mano -- justo el caso real
; reportado en campo: instalar esta versión en una notebook que todavía
; tenía una anterior (con otro nombre de producto) instalada y corriendo.
;
; Dos problemas que esto evita:
; 1. El puerto 5136 es fijo e igual para todas las versiones (ver
;    src-tauri/src/lib.rs) -- si el backend de la versión vieja seguía
;    corriendo, la ventana nueva terminaba hablando por accidente con ESE
;    backend ajeno (visto en campo como un 404 crudo de WebView2).
; 2. Cada instalación tiene su propia modbus_scada.db junto a su .exe
;    (%LOCALAPPDATA%\<nombre de la app>\ -- ver EJECUTABLE-CAMPO.md), así
;    que el instalador de ESTA versión nunca toca la carpeta de una
;    versión anterior con otro nombre por su cuenta. Sin esto, un técnico
;    puede terminar viendo (o validando el PIN contra) datos de la
;    instalación vieja sin saberlo.
;
; Solo se tocan nombres de producto ANTERIORES conocidos, nunca la carpeta
; de esta misma instalación -- reinstalar/actualizar "Interrogador
; portátil" sobre sí mismo no borra su propia base de datos.
!macro NSIS_HOOK_PREINSTALL
  nsExec::Exec 'taskkill /IM app.exe /F'
  nsExec::Exec 'taskkill /IM modbus-scada-api.exe /F'
  nsExec::Exec 'taskkill /IM ModbusScada.Api.exe /F'
  Sleep 500

  RMDir /r "$LOCALAPPDATA\ModbusScadaCampo"
  RMDir /r "$LOCALAPPDATA\mx.ich.modbusscada.campo"
!macroend
