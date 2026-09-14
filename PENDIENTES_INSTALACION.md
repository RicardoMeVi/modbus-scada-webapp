# Pendientes

Lo que falta no es instalación de software (eso ya está resuelto — ver
`EJECUTABLE-CAMPO.md` para el ejecutable de campo, o `npm install` +
`dotnet restore` para desarrollo normal). La prueba real contra la UTD ya
se hizo y respondió con datos reales — ver `CONTEXTONuevo.md` (versión 5)
para el detalle completo de esas sesiones. Lo que queda es afinar detalles
puntuales del mapa de registros y decisiones de producto menores.

## 1. Alarmas: offset y polaridad sin confirmar

Se descubrió (sección 3 de `CONTEXTONuevo.md`) que Datos del sitio/SMS/FTP
necesitaban un ajuste de dirección de **-1** respecto a lo que decía el
manual — confirmado con ModScan sobre la UTD real. **Alarmas (sección 3.5)
todavía no se retesteó con este hallazgo.** Si al leerlas da siempre cero
(el mismo síntoma que tenía NSM antes de corregirse), aplicarles el mismo
-1. También sigue sin confirmar la polaridad de los bits (asumida 1 =
alarma activa).

## 2. SMS: probar a fondo con la conexión directa

Datos del sitio (RFC, NSM, NSUE, NSUT, Latitud, Longitud, Unidad de
Verificación) ya se probó extensamente con la UTD real conectada directo,
con el handshake de escritura ya automatizado (ver "Ya resuelto" abajo).
FTP también: guardado de los 4 campos de texto e IP, y el envío real
(botón "Enviar") ya confirmados con hardware real (ver "Ya resuelto").
**SMS sigue sin probarse con el mismo nivel de detalle** -- comparte el
mismo código de envío que FTP (`DispararEnvioAsync`), pero
`RegistroSmsTipoMensaje`/`CoilEnvioSms` (23/25) se implementaron por
analogía, sin una captura propia del proyecto Kinco confirmándolos como
sí la tiene FTP.

## 2.1 Fecha/Hora: el PLC revierte la escritura, no es un bug de la app

El flujo de dos pasos Modificar→Guardar (calcado del equipo físico, ver
`CONTEXTONuevo.md` sección 3.1) ya está confirmado que escribe
correctamente -- el cambio se ve reflejado en la UTD física un instante
después de guardar. Pero **el PLC lo revierte solo, en 1-2 segundos**
(pisa esos registros con su reloj real en cada ciclo de escaneo, mismo
comportamiento que hace que Fecha/Hora sea "una foto fija" en general).
No hay nada más para ajustar de este lado -- ya está comunicado al equipo
de firmware de la UTD. Se intentó confirmar esta hipótesis revisando el
programa PLC real (`MT-151.h`) que el usuario compartió parcialmente,
pero las secciones vistas hasta ahora no muestran esa lógica
explícitamente -- pendiente que el usuario comparta el resto del
programa (tiene un programa aparte para abrirlo) si quiere profundizar.

## 2.2 Fecha/Hora: dirección de Minutos/Segundos, misterio sin resolver

El offset -1 confirmado para el resto del mapa predice correctamente
Día/Mes/Año/Hora (699/700/701/702), pero **no** Minutos/Segundos: la
predicción del -1 (704/706, derivada de las direcciones crudas del
proyecto Kinco real) se probó y el usuario confirmó que la lectura
empeoró -- se revirtió a los valores empíricamente correctos (703/704,
ver `FechaHoraRegistros.cs`). No se sabe todavía por qué esos dos campos
no siguen el mismo patrón que el resto.

## 3. Medidores: orden de bytes sin confirmar

Caudal instantáneo/Totalizado (direcciones 9/11, confirmadas sin ajuste de
offset, sección 3.6) son valores de 32 bits — el manual no especifica el
orden de bytes (ABCD/DCBA/BADC/CDAB). Se asume float32 + ABCD por ahora,
sin confirmar contra un caudal real distinto de 0.

## 4. Nivel del tanque / Bomba / Setpoint

No están en la especificación del Interrogador portátil — se sacaron del
dispositivo real (commit `2973dfd`), quedan solo en el simulador de
desarrollo. Si en algún momento se identifican los registros reales
equivalentes (si es que existen), agregarlos ahí.

## Ya resuelto (no repetir)

- **La prueba real con la UTD conectada**: hecha. Responde con datos
  reales, confirmados con ModScan y con la app.
- **Offset de direcciones**: corregido. Datos del sitio/SMS/FTP necesitan
  -1 respecto al manual (confirmado con ModScan real, ver
  `CONTEXTONuevo.md` sección 3). Medidores confirmados correctos **sin**
  ese ajuste. Fecha/Hora es un caso mixto: Día/Mes/Año/Hora **sí** llevan
  el -1, pero Minutos/Segundos no -- ver pendiente 2.2 arriba y
  `CONTEXTONuevo.md` sección 3.1.
- **Contraseña UV -- escritura resuelta**: dirección real confirmada en
  250. Una escritura aislada (un solo write) nunca persistía; la solución
  fue replicar el flujo del Interrogador portátil (reafirmar la
  contraseña vigente antes de escribir la nueva -- dos writes en
  secuencia, `SiteConfigModbusIO.EscribirContrasenaUtdAsync`). Confirmado
  con hardware real, probando muchas veces seguidas desde la app: persiste
  ~9 de cada 10 veces. La falla ocasional que queda la atrapa la
  reconfirmación general (ver más abajo) -- ya no está excluida de esa
  reconfirmación como al principio.
- **Se reescribía todo el formulario en cada guardado**: antes, guardar
  "Datos del sitio"/SMS/FTP reescribía TODOS los campos con valor, aunque
  el usuario solo hubiera tocado uno -- más lento y más exposición
  innecesaria al bug de abajo en campos que ni se querían cambiar. Ahora
  `DispositivosController` calcula qué campos realmente cambiaron y solo
  esos se escriben (`ISiteConfigWriter.EscribirAsync` recibe el set de
  nombres modificados) -- calcado del propio equipo real, que tampoco
  reescribe un campo si no lo editaste.
- **Guardado con falso positivo**: `EscribirCampoAsync` confirmaba con una
  relectura inmediata, pero eso podía dar éxito falso si el equipo
  "flasheaba" el valor nuevo un instante y lo revertía después (visto con
  Contraseña UTD, y reproducido con Hora/Minuto de FTP en un campo sin
  ninguna relación). Solución en dos etapas, para no elegir entre rápido y
  confiable:
  1. Reconfirmación corta y sincrónica (300ms, `SiteConfigModbusIO.EsperaCorta`)
     antes de responder al guardado -- atrapa la mayoría de los reverts sin
     sentirse lento.
  2. Revisión demorada en segundo plano (~1.7s más, `EsperaLarga`, corre
     después de ya haber respondido -- `RealSiteConfigWriter.RevisarDespuesAsync`)
     que relee de nuevo; si algo se escapó de la corta, avisa aparte por
     SignalR (`guardadoNoSostenido`, escuchado en `useModbusHub`/`App.jsx`).
  Aplica a todos los campos de Datos del sitio/SMS/FTP, incluida
  Contraseña UTD (dejó de estar excluida una vez que se confirmó que su
  escritura persiste la gran mayoría de las veces -- ver más abajo).
- **Hora/Minuto de envío automático de FTP**: estaban declarados como
  strings de 11/15 registros (copiado por error de Latitud/Longitud en el
  manual) -- en realidad son registros de 16 bits simples, igual que en
  SMS. Confirmado con hardware real: la pantalla física de la UTD muestra
  el valor crudo sin decodificar ("48 : 53 hrs"). El largo viejo hacía que
  guardar la hora pisara el registro del minuto. Corregido en
  `SiteRegisterMap.cs` (la dirección ya estaba bien, solo el tipo estaba
  mal).
- **La app instalada nunca escribió logs**: el plugin de logging de Tauri
  (`src-tauri/src/lib.rs`) solo se registraba `if cfg!(debug_assertions)`
  -- pero `tauri build`/`tauri:build` (lo que genera el `.exe` de campo)
  siempre es release, así que nunca se creaba ningún archivo de log en una
  instalación real, para nada (no era específico de esta medición de
  tiempos). Corregido: el plugin se activa siempre. Los logs quedan en
  `%LOCALAPPDATA%\mx.ich.modbusscada.campo\logs\`.
- **Relación Mobicon MT-151 / UTD**: aclarada del todo. Son sistemas
  separados, sin relación — el Mobicon nunca tuvo los datos de la UTD.
  El software no usa el Mobicon para nada; se conecta directo al conector
  de 5 pines de la UTD.
- **Handshake de control de escritura**: confirmado que hace falta, y
  totalmente automatizado. Dirección real encontrada por prueba directa
  (diff de holding registers antes/después de mover el toggle físico):
  registro 26. El backend ahora lo prende antes de escribir cualquier
  campo de Datos del sitio/SMS/FTP y lo devuelve a la UTD al terminar —
  ya no hace falta ningún paso manual en el menú secreto de la UTD (ver
  sección 4 de `CONTEXTONuevo.md`).
- **Fecha/Hora "congelada"**: explicado (es una foto fija, no un reloj en
  vivo) y mitigado con un sincronizador automático cada ~5 min
  (`ModbusPollingService.CiclosPorSincronizarReloj`).
- **Bug de borrado silencioso de NSM/NSUE**: una lectura corrupta (glitch
  de comunicación) podía vaciar un campo y luego, en el siguiente guardado
  de cualquier campo de esa pantalla, esa cadena vacía se reescribía al
  equipo real, borrando el dato de verdad. Corregido: una lectura inválida
  ahora se descarta (el campo queda en null, no en el valor viejo ni en
  vacío persistente).
- **Badge "En línea" pegado al desconectar**: corregido, ahora se
  reevalúa periódicamente aunque no lleguen lecturas nuevas.
- **"Vuelve al valor viejo" por unos segundos después de guardar**: era
  una condición de carrera entre el guardado y el refresco periódico de
  `useDispositivos` — corregido en Datos del sitio, FTP y SMS.
- **`modbus_scada.db` de una instalación anterior no gana columnas
  nuevas sola**: `EnsureCreated()` no migra un archivo ya existente.
  Se agregó una auto-reparación de esquema en `Program.cs` para columnas
  nuevas simples (nullable) — no reemplaza una migración real para
  cambios más grandes (renombres, tipos, drops).
- Control de acceso humano (menú + contraseña del HMI físico): replicado
  como el modal "Unidad de Verificación" con PIN.
- Bloqueo de Kaspersky sobre `mbpoll.exe`: ya no aplica — el proyecto no
  depende de `mbpoll` para nada, la detección de puerto usa NModbus
  directo (`PuertoSerialDetector`).
- **Infraestructura Mock/Postgres eliminada por completo**: el único
  despliegue vigente es el ejecutable de campo (Tauri + SQLite) -- se
  borraron `MockModbusWriter`/`MockModbusPollingService`/
  `MockDataSeeder`/`NullSiteConfigWriter`, toda la carpeta `Migrations/`,
  las dependencias de Npgsql/EF InMemory/EF Design del `.csproj`, y las
  banderas `useMockData`/`usarPostgres`/`usarSqlite` de `Program.cs` (que
  ahora siempre usa SQLite + los servicios reales).
- **Falsa alarma "no se pudo conectar con el backend"**: `useDispositivos`
  trataba un reintento normal de arranque como error visible. Corregido
  para que un reintento se vea como "Cargando…", sin mostrar error.
- **IP de FTP no reflejaba cambios hechos en el equipo físico**: una
  validación de formato IPv4 (`Ipv4Regex`) rechazaba la lectura completa
  cada vez que el registro corrupto 442 le agregaba basura al final de una
  IP corta. Se excluyó ese registro del rango de lectura y, después, se
  eliminó la validación de formato por completo -- el campo acepta
  cualquier texto.
- **Falso "no se pudo guardar" en campos de texto largos**: la
  confirmación releía el valor (truncado por el equipo) y lo comparaba
  contra el string original sin truncar. Corregido truncando el valor en
  memoria antes de escribir, para comparar como corresponde.
- **Escritura de FTP de largo dinámico + bug real de superposición
  Contraseña/Carpeta**: antes se escribía siempre el bloque completo
  (relleno con ceros); ahora solo se escribe `texto + 1` registros como
  máximo, nunca más -- de paso corrigió una superposición real entre
  Contraseña (183-199) y Carpeta (198-214) que databa de antes de esta
  sesión.
- **Envío real de SMS/FTP**: confirmado con hardware real para FTP (botón
  "Enviar" dispara `RegistroFtpTipoMensaje`+`CoilEnvioFtp`). SMS comparte
  el mismo código pero no se probó de forma independiente (ver pendiente
  2 arriba).
- **Pantalla SMS sin botón "Guardar"**: Número/Hora/Minuto de envío nunca
  se podían guardar. Agregado.
- **Alarmas no se refrescaba solo (rojo→verde)**: había que salir y
  volver a entrar a la pantalla. Corregido con refresco periódico cada 3s
  (`useAlarmas`), igual que el resto de las pantallas.
- **Experimento descartado -- auto-guardado por campo + candado de
  escritura fijo en 1**: se construyó y se probó un rediseño completo
  (sin botón "Guardar" explícito, escritura por campo al vuelo, candado
  del registro 26 tomado por sesión de pantalla en vez de por guardado)
  en Datos del sitio y FTP. El usuario pidió revertirlo por completo
  ("Regresa el botón de guardar a como estaba, anula lo de la escritura y
  guardado automático") -- se volvió al flujo original de botón
  "Guardar" + candado tomado/devuelto por guardado puntual en las tres
  pantallas, conservando el envío real de SMS/FTP que sí se mantuvo.
- **Fecha/Hora -- flujo de dos pasos Modificar/Guardar**: implementado
  calcando el comportamiento físico real del equipo (ver
  `CONTEXTONuevo.md` sección 3.1). Confirmado que la escritura en sí
  funciona (se ve el cambio en la UTD física); el PLC revirtiéndolo solo
  después es un problema de fondo aparte, ver pendiente 2.1 arriba.
