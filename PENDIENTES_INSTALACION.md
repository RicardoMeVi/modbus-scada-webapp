# Pendientes

Lo que falta no es instalación de software (eso ya está resuelto — ver
`EJECUTABLE-CAMPO.md` para el ejecutable de campo, o `npm install` +
`dotnet restore` para desarrollo normal). La prueba real contra la UTD ya
se hizo y respondió con datos reales — ver `CONTEXTONuevo.md` (versión 5)
para el detalle completo de esas sesiones. Lo que queda es afinar detalles
puntuales del mapa de registros y decisiones de producto menores.

## 2.1 Fecha/Hora: el PLC revierte la escritura -- CONFIRMADO que no es un bug de la app

El flujo de dos pasos Modificar→Guardar (calcado del equipo físico, ver
`CONTEXTONuevo.md` sección 3.1) funciona del lado de la app: el botón
refleja "Modificar"→"OK" sostenido igual en la interfaz y en la UTD
física (confirmado con hardware real), y el valor se escribe. Pero **el
valor no se guarda** -- se revierte.

**Confirmación definitiva (hardware real, sesión 2026-09-17): el problema
es 100% del PLC/firmware de la UTD, no de la app.** El usuario probó
cambiar Fecha/Hora directo desde el menú físico de la UTD (sin la app, sin
Modbus, sin ningún paso nuestro de por medio) y **tampoco se guarda ahí**.
Esto descarta cualquier duda de que el candado de escritura, el pulso del
Coil 11/registro 716, o algo del lado del software estuviera interfiriendo
-- el propio equipo, operado 100% localmente por su propio técnico, no
sostiene un cambio de Fecha/Hora. Confirma la hipótesis de que el PLC pisa
los registros 699-704 con su reloj real en cada ciclo de escaneo, sin
condición que lo evite ni siquiera para una edición local -- ya
comunicado al equipo de firmware de la UTD, no hay nada más para ajustar
de este lado. Se intentó confirmar esta hipótesis revisando el programa
PLC real (`MT-151.h`) que el usuario compartió parcialmente, pero las
secciones vistas hasta ahora no muestran esa lógica explícitamente --
pendiente que el usuario comparta el resto del programa (tiene un
programa aparte para abrirlo) si quiere profundizar, aunque con esta
confirmación de hardware ya no hace falta para saber que no es un
problema nuestro.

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

## Ya resuelto (no repetir)

- **"Nivel del tanque"/"Bomba"/"Setpoint" -- confirmado que NO aplica,
  no es algo pendiente de investigar.** Nunca fueron parte de la UTD real:
  vienen del `CONTEXTO.md` inicial del proyecto, un ejemplo genérico de
  aprendizaje de Modbus (simulador de tanque con bomba) armado antes de
  tener el manual real del Interrogador portátil (investigado y
  confirmado en el commit `2973dfd`). Ya se habían sacado del dispositivo
  real entonces, quedando solo en `MockDataSeeder.cs` para el simulador de
  desarrollo -- y esta sesión borró `MockDataSeeder.cs` por completo (ver
  más abajo), así que ya no existen en ningún lado, ni real ni simulado.
  Se limpiaron los restos muertos que quedaban en el frontend: el filtro
  de "lecturas destacadas" de `Dashboard.jsx` (incluía esos dos nombres
  junto a los medidores reales, nunca iban a matchear nada), el mapa de
  traducción `i18n/registros.js` (con su comentario apuntando a
  `MockDataSeeder.cs`, ya borrado), y las claves `dashboard.encendido`/
  `apagado`/`registros.nivelTanque`/`registros.bomba` de `es.json`/
  `en.json`. "Setpoint" nunca tuvo ni siquiera una clave de traducción --
  era puramente una mención en este documento, sin ningún código atado.
- **Alarmas: offset y polaridad -- CONFIRMADO con hardware real, no hace
  falta el ajuste -1.** Sesión 2026-09-18: el usuario forzó dos alarmas
  reales (Falla CA/Alimentación y Falla Comm Tx Caudal, cortando lo que
  corresponde en el sitio) y además el ciclo normal de conexión de
  GSM/GPRS del Mobicon, comparando la pantalla física "Estados/Alarmas"
  de la UTD contra la pantalla Alarmas de la app al mismo tiempo. Las 6
  coincidieron exactamente (Alimentación, Batería, Comunicación Tx
  Caudal, GSM, GPRS, IHM) -- registros 15/29 tal cual (sin -1) y la
  polaridad asumida (1 = alarma activa) están bien. Mismo patrón que
  Fecha/Hora y Medidores (tampoco llevan el ajuste), a diferencia de
  Datos del sitio/SMS/FTP que sí lo necesitaron. De paso quedó
  revalidado en la misma prueba el arreglo de "Alarmas pegadas al
  desconectar" (ver más abajo): mientras el equipo estuvo desconectado,
  las 6 tarjetas mostraron "Sin dato" correctamente, no el último valor
  congelado.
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
- **Alarmas/GSM/GPRS se quedaban "pegadas" al desconectar el equipo
  físico**: `GET .../alarmas` devuelve el último valor leído del registro
  sin ningún chequeo de antigüedad (`UltimoValorAsync`) -- al desconectar
  la UTD, esa lectura vieja se seguía mostrando como si todo siguiera
  bien (mismo síntoma que ya se había resuelto para el badge "En
  línea"/"Desconectado" del topbar, pero no se había aplicado acá).
  Corregido reutilizando el mismo booleano `equipoConectado`
  (`useEquipoConectado`, exige una lectura real de algún registro en los
  últimos 20s) en `useAlarmas`: mientras el equipo no esté conectado, la
  pantalla Alarmas y las tarjetas GSM/GPRS/IHM de SMS/FTP muestran "sin
  dato" en vez del último valor congelado.
- **"Enviado" no significa que el SMS ya salió -- el botón ahora espera a
  GSM/GPRS.** El usuario confirmó con hardware real: al conectar la UTD y
  apretar "Enviar", la app dice "Mensaje enviado" de inmediato (eso solo
  confirma que la UTD aceptó el comando por Modbus), pero el SMS de
  verdad sale recién cuando el **Mobicon** (el módulo GSM/GPRS del sitio,
  sin relación con los registros de la UTD -- sección 2 de
  `CONTEXTONuevo.md`) termina de conectarse a la red después de prender.
  Se agregó un gate en vivo: el botón "Enviar" de la pantalla SMS queda
  deshabilitado (con tooltip explicando por qué) hasta que las tarjetas
  GSM y GPRS de esa misma pantalla digan "Conectado" (`FichaSms.jsx`,
  usa el mismo `GET .../alarmas` que ya alimentaba esas tarjetas).
- **Envío real de SMS/FTP**: confirmado con hardware real para ambos.
  Botón "Enviar" (FTP: `RegistroFtpTipoMensaje`+`CoilEnvioFtp`). Para SMS,
  además, se confirmó el **envío automático programado**: se cambia y
  guarda la Hora/Minuto de envío desde la app, y la UTD real manda el
  mensaje sola cuando llega esa hora -- confirma que
  `RegistroSmsTipoMensaje`/`CoilEnvioSms` (23/25, implementados por
  analogía con FTP) están bien, y que el flujo completo (guardar
  horario + disparo automático del lado UTD) funciona de punta a punta.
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
- **Fecha/Hora -- flujo de dos pasos Modificar/Guardar (v3)**: implementado
  calcando el comportamiento físico real del equipo -- Coil 11 + Registro
  716 sostenidos durante toda la edición, no un pulso corto (ver
  `CONTEXTONuevo.md` sección 3.1). Confirmado con hardware real que el
  botón se refleja igual en la app y en la UTD física ("Modificar"→"OK"
  sostenido). El PLC revirtiendo el valor guardado es un problema de
  fondo aparte, ahora confirmado 100% ajeno a la app (ver pendiente 2.1
  arriba -- ni editando directo en el menú físico de la UTD se guarda).
