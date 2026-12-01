# Contexto del Proyecto — Sistema SCADA/IoT Modbus (React + .NET)

> Este documento resume todas las decisiones de arquitectura, aprendizajes y
> contexto técnico definidos antes de empezar la implementación. Está pensado
> para que cualquier desarrollador (o una IA como Claude Code) pueda retomar
> el proyecto sin perder contexto.
>
> **Versión 4** — primera sesión con la UTD real conectada y respondiendo.
> Confirma con hardware (ModScan) que las direcciones Modbus de Datos del
> sitio/SMS/FTP necesitan un ajuste de **-1** respecto a lo que decía la
> versión anterior de este documento (ver sección 3), aclara que el
> **Mobicon nunca tuvo los datos de la UTD** (son dos sistemas separados,
> no relacionados), y confirma que el handshake de control de escritura de
> la sección 4 sí hace falta en la práctica.
>
> **Versión 5** — se eliminó por completo la infraestructura de
> Mock/Postgres: el único despliegue vigente es el ejecutable de campo
> (Tauri + SQLite). Se corrigió un bug de
> lectura de la IP de FTP (registro corrupto 442 + validación de formato
> demasiado estricta -- la validación de IP se eliminó) y un falso "no se
> pudo guardar" en campos de texto largos (comparaba contra el valor sin
> truncar). Las escrituras de texto de FTP pasaron a ser de largo
> dinámico (solo se escribe `texto+terminador`, nunca el bloque completo)
> para no volver a pisar el campo vecino -- de paso destapó y corrigió un
> bug real de superposición entre Contraseña y Carpeta de FTP (sección
> 3.3). El envío real de SMS/FTP (botón "Enviar") quedó confirmado
> funcionando con hardware real (sección 3.3/3.4). Se probó y se
> **revirtió** un rediseño grande (auto-guardado por campo + candado de
> escritura por sesión) porque el usuario prefirió el flujo original con
> botón "Guardar" explícito -- ver sección 4. Fecha/Hora pasó a un flujo
> de dos pasos Modificar→Guardar calcado del equipo físico (sección 3.1),
> con un hallazgo importante: el offset -1 que aplica a Datos del
> sitio/SMS/FTP **también aplica a Día/Mes/Año/Hora**, pero no de forma
> consistente a Minutos/Segundos (misterio sin resolver, ver 3.1). El
> problema de fondo de Fecha/Hora (el PLC revierte el valor solo, en
> 1-2s) sigue sin resolverse desde este lado -- ya escalado al equipo de
> firmware de la UTD.
>
> **Versión 6** — Confirmado con hardware real que el **envío automático
> programado de SMS funciona de punta a punta**: se cambia/guarda la
> hora de envío desde la app y la UTD manda el mensaje sola a esa hora
> (sección 3.4). Fecha/Hora pasó de v2 (pulso corto del Coil 11 antes de
> escribir) a **v3** (Coil 11 + Registro 716 sostenidos durante toda la
> edición, no un pulso), corrigiendo un malentendido sobre cómo se
> comporta el botón físico "Modificar"/"OK" -- confirmado que ahora se
> refleja igual en la app y en la UTD real (sección 3.1). Y lo más
> importante: se confirmó que el problema de persistencia de Fecha/Hora es
> **100% del firmware de la UTD, no de la app** -- el usuario probó
> cambiar la fecha/hora directo en el menú físico del equipo (sin la app
> de por medio) y tampoco se guarda ahí.
>
> **Versión 7** — Confirmado con hardware real que **Alarmas (sección 3.5)
> NO necesita el ajuste -1**, y que la polaridad asumida (1 = alarma
> activa) es correcta: el usuario forzó dos alarmas reales (Falla
> CA/Alimentación y Falla Comm Tx Caudal) y el ciclo de conexión GSM/GPRS
> del Mobicon, comparando la pantalla física "Estados/Alarmas" de la UTD
> contra la pantalla Alarmas de la app -- las 6 coincidieron
> exactamente. Cierra el último punto del mapa de registros que quedaba
> sin confirmar contra hardware real (junto con Fecha/Hora, Medidores,
> Datos del sitio, SMS y FTP).
>
> **Versión 8** — Agregado y confirmado con hardware real el indicador
> global de **memoria USB** (barra superior, visible desde cualquier
> pantalla): detecta cuando hay una USB puesta en el puerto de la UTD (no
> en la notebook) y permite disparar "Guardar bitácora en USB" y "Expulsar
> USB" a distancia, igual que los dos botones de la pantalla física
> "Estado USB" del Interrogador Portátil (sección 3.7). Confirma que el
> offset -1 (sección 8.3) también aplica a estas tres direcciones, pese a
> que el manual y el proyecto Kinco coinciden entre sí en los valores sin
> el ajuste (1001/122) -- las direcciones reales de cable resultaron ser
> 1000/121, encontradas pulsando cada candidato contra hardware real y
> mirando la reacción física en la UTD. También quedó documentado un
> descuido del propio flujo de build: `npm run tauri:build` empaqueta el
> sidecar que ya esté copiado en `frontend/src-tauri/binaries/` -- no
> reconstruye el backend por su cuenta. Hay que correr
> `scripts/build-campo.ps1` primero siempre que cambie código del backend,
> o el instalador termina con un sidecar viejo aunque la fuente ya esté
> corregida (pasó acá: el primer instalador con las direcciones corregidas
> en el código seguía teniendo, empaquetado, el binario de una corrida
> anterior).
>
> **Estado actual:** el sistema descrito acá ya está implementado y
> compila/corre (ver `EJECUTABLE-CAMPO.md` para el ejecutable de campo).
> Las secciones 12 y 13 de abajo describían el plan *antes* de programar
> nada — quedan como referencia histórica; lo que realmente falta hoy está
> en `PENDIENTES_INSTALACION.md`.

## 1. Objetivo del proyecto

Construir un sistema tipo SCADA/HMI web para monitoreo y control remoto de
un sistema de **extracción de agua de pozos**, que actualmente usa un
esquema de HMIs Kinco dedicadas ("la lonchera" — apodo interno del sistema
viejo a reemplazar). El nuevo sistema debe:

- Reemplazar el flujo manual/portátil actual (ver sección 2) por un
  dashboard web permanente y remoto, accesible desde cualquier dispositivo.
- Ser **escalable a múltiples pozos/sitios** sin modificar código para cada
  nuevo dispositivo — solo agregar configuración.
- Desarrollarse en VS Code (indicación directa del responsable del
  proyecto): la vía es **programar el sistema propio**, no configurar una
  herramienta HMI de terceros (se descarta Kinco DTools o Ignition como
  producto final; Ignition solo se usó como entorno de aprendizaje de la
  teoría Modbus).

## 2. Arquitectura de comunicación real — CONFIRMADA (con matiz importante)

Existen **dos dispositivos Kinco distintos** en el sistema actual, y es
clave no confundirlos:

| Dispositivo | Rol Modbus | Descripción |
|---|---|---|
| **Interrogador Portátil** | Maestro (Master) | HMI Kinco portátil que un técnico conecta manualmente vía cable RS-485 al sitio, para leer/editar datos operativos. Herramienta de mantenimiento humano, no permanente. Es la que "se manipulan los datos, fecha, dirección, etc." en las fotos del sitio -- **este es el rol que el sistema nuevo reemplaza**, la UTD (fila de abajo) no se toca. |
| **UTD (Unidad Terminal de Datos)** | Esclavo (Slave) | HMI Kinco fija en el sitio, con ID Modbus = 1. Contiene los datos reales del pozo -- es "donde solo se ven los cambios hechos" en las fotos del sitio. **Confirmado con hardware real: NO tiene relación con el Mobicon MT-151** (ver nota más abajo) -- es un equipo aparte, de otro fabricante. |

**Decisión de arquitectura confirmada:** el nuevo backend .NET debe actuar
como **maestro Modbus, conectándose directamente a la UTD** — es decir,
el sistema propio **reemplaza el rol del Interrogador Portátil**, pero de
forma permanente, remota y automatizada (polling continuo), en vez de una
conexión manual y esporádica por parte de un técnico.

```
                    (sistema viejo, manual)
[Interrogador Portátil - Kinco] --RS-485/Modbus RTU--> [UTD - Kinco, Slave ID 1]
                                                                  │
                    (sistema nuevo, a construir)                 │
[Backend .NET - NModbus] -----------RS-485/Modbus RTU------------┘
         │
         │ SignalR (tiempo real) + REST API
         ▼
   Front React (dashboard)
```

### Parámetros de comunicación serial CONFIRMADOS

```
Protocolo:    Modbus RTU
Interfaz:     RS-485
Slave ID:     1 (UTD)
Baud Rate:    9600
Data Bits:    8
Parity:       None
Stop Bits:    1
Pines:        Pin 1 = B, Pin 6 = A (polaridad crítica)
```

Esto resuelve el pendiente que existía sobre si sería TCP o RTU: **es
Modbus RTU serial**, no TCP. El backend .NET necesita un adaptador
USB-RS485 (probado: Manhattan USB→Serial RS-232 + conversor ADAM-4522
RS-232→RS-485) conectado **directo al conector de 5 pines de la UTD**
(Pin 1 = B, Pin 6 = A) para funcionar.

**Nota sobre el Mobicon MT-151 — CONFIRMADO, resuelve la duda de versiones
anteriores:** el Mobicon **no tiene ninguna relación con la UTD ni con sus
datos**. Son dos sistemas de fabricantes distintos que conviven en el
mismo gabinete del pozo:
- El Mobicon es un módulo de telemetría GSM/GPRS de Inventia. Su Port1
  (terminales de tornillo, RS-232/485) normalmente actúa como **maestro**
  Modbus hacia **otros** equipos del sitio (medidores de caudal/eléctricos
  -- confirmado con el instalador original del equipo), sin relación con
  la UTD. Su Port2 (RJ-12, RS-232) responde como **esclavo**, con la Kinco
  como maestro leyendo esos mismos datos de medidores para mostrarlos en
  su pantalla.
- Se probó extensamente usar el Mobicon como puente (Port1↔Port2 en modo
  Transparent) para llegar a la UTD indirectamente -- funcionó de forma
  intermitente, pero **nunca hizo falta**: conectando el adaptador
  USB-RS485 directo al conector de 5 pines de la UTD (el mismo que usa el
  Interrogador Portátil) se llega a los datos reales sin ningún salto
  extra, con muchísima más estabilidad.
- **Decisión final: el software de este proyecto no usa el Mobicon para
  nada.** Si en el futuro alguien migra el control del pozo al Mobicon
  (proyecto de automatización aparte, con recableo de sensores/bomba), eso
  requeriría un mapa de registros completamente nuevo y una decisión de
  arquitectura distinta -- no es una extensión de lo que hay hoy.

## 3. Mapa de variables Modbus — CONFIRMADO (fuente: manual oficial)

Fuente: "Especificaciones Interrogador Portátil — ICH PSI". Estas son las
direcciones reales que el backend .NET debe usar con NModbus para
leer/escribir en la UTD (Slave ID 1).

**Offset: CORREGIDO en esta versión -- las tablas 3.2/3.3/3.4 de abajo YA
tienen el ajuste aplicado (-1 respecto a la "Dirección Modbus" que trae el
manual original).** Versiones anteriores de este documento decían "sin
ajuste", basado en una mala lectura de las capturas de modscan del propio
manual: el campo de entrada de esas capturas decía `Address: 0699` /
`Address: 0031`, pero la fila de resultado se etiquetaba `40700` / `40032`
(ModScan/ModScan32 le suman 1 a la dirección cruda solo para mostrar la
etiqueta en formato "4xxxx"). Se interpretó esa etiqueta como "se consultó
700/32 tal cual", cuando en realidad ya se había consultado 699/31 -- el
ajuste -1 **ya estaba aplicado** en las propias capturas del manual, solo
que mal leído.

**Confirmado con hardware real** (no solo reinterpretando el manual):
ModScan32 sobre la UTD real, campo NSM -- el primer carácter de un valor
de prueba ("h" de "holaaa") apareció en la dirección cruda **43**, no 44
(la "Dirección Modbus" que documenta el manual para NSM). 43 es
exactamente el número de la columna "Dirección HMI UTD" (RW) de esa misma
fila de la tabla -- es decir, **la columna "RW" es la dirección Modbus
real a usar, no la columna "Dirección Modbus"** (que en realidad está en
numeración 1-based/PLC-style, no en la numeración base-0 del PDU).

**Ojo, esto NO aplica parejo a todo el mapa:** Medidores (3.6) y Alarmas
(3.5) se confirmaron correctos **tal cual** los documenta el manual (sin
este ajuste) -- probado con hardware real. Fecha/Hora (3.1) es un caso
mixto, actualizado en la versión 5 de este documento: Día/Mes/Año/Hora
**sí** llevan el ajuste -1 (igual que Datos del sitio/SMS/FTP), pero
Minutos y Segundos **no** -- ver el detalle y el misterio sin resolver en
3.1. El offset -1 confirmado aplica de lleno a **Datos del sitio, SMS y
FTP** (3.2, 3.3, 3.4) -- ya reflejado en `SiteRegisterMap.cs` y en las
tablas de abajo.

### 3.1 Fecha y hora
**ACTUALIZADO en la versión 5 -- corrige lo que decían versiones
anteriores de este documento.** Las direcciones reales, confirmadas con
hardware (el usuario comparó en vivo la lectura de la app contra la
pantalla física de la UTD), son un bloque consecutivo con el mismo ajuste
**-1** que Datos del sitio/SMS/FTP -- salvo dos campos que no siguen ese
patrón, ver el "misterio sin resolver" más abajo:

| Variable | Dir. Modbus (real, confirmada) | Dir. cruda proyecto Kinco (con -1 aplicado) | Tipo |
|---|---|---|---|
| Día | 699 | 699 | 16 bits |
| Mes | 700 | 700 | 16 bits |
| Año | 701 | 701 | 16 bits |
| Hora | 702 | 702 | 16 bits |
| Minutos | **703** | 704 (predicho por -1, INCORRECTO) | 16 bits |
| Segundos | **704** | 706 (predicho por -1, INCORRECTO) | 16 bits |

Implementado en `backend/ModbusScada.Api/Services/FechaHoraRegistros.cs`
(`Mapa`), que se auto-aplica en cada arranque vía
`FechaHoraRegistros.AsegurarDirecciones` (no hace falta migración manual
si esta tabla cambia).

**Misterio sin resolver -- Minutos/Segundos no siguen el ajuste -1.**
El proyecto Kinco real de la UTD (pantalla "21:Fecha Hora", componentes
NI6-NI11) muestra direcciones crudas 700/701/702/703/705/707 para
Día/Mes/Año/Hora/Minutos/Segundos. Aplicando el mismo -1 confirmado para
el resto del mapa, eso predice Minutos=704/Segundos=706 -- se probó ese
cambio y **el usuario confirmó que la lectura empeoró** (antes sí leía
bien, comparando en vivo contra la pantalla física). Se revirtió a los
valores empíricamente correctos (703/704). Día/Mes/Año/Hora sí coinciden
con la predicción del -1, así que no es que el ajuste esté mal en
general -- solo estos dos widgets del proyecto Kinco no siguen el mismo
patrón que el resto, por una razón todavía no identificada. Hasta
entender esa diferencia, confiar en el valor validado con hardware real
por sobre el derivado del proyecto Kinco (documentado también como
comentario en `FechaHoraRegistros.cs`).

**Confirmado con hardware real: este registro es una foto fija, no un
reloj en vivo.** La UTD no lo actualiza sola con el paso del tiempo -- solo
cambia cuando algo le escribe un valor nuevo explícitamente (el flujo
"Modificar" → "OK" del Interrogador/de la app). Por eso, aunque el panel
físico de la UTD sí tickea segundo a segundo (lee su reloj interno
directo, sin pasar por este registro espejo), lo que se lee acá por Modbus
se queda congelado hasta la próxima escritura. `ModbusPollingService`
implementa un "sincronizador" que le escribe la hora actual cada ~5
minutos (`CiclosPorSincronizarReloj`) para que no se desfase demasiado,
imitando el mismo gesto manual del Interrogador -- ver comentario en el
código para el porqué de ese intervalo (no pisar ediciones manuales
recientes del usuario).

**Flujo de edición de dos pasos (Modificar → Guardar) -- calcado del
equipo físico, v3.** El técnico en la UTD real primero aprieta
"Modificar" (el botón pasa a "OK" y se queda así, sostenido, hasta que se
aprieta "OK" -- recién ahí vuelve a "Modificar"), edita, y aprieta ese
mismo botón para confirmar. Se replicó igual en `FichaFechaHora.jsx`:
"Modificar" llama a `POST /fecha-hora/modificar`
(`RealModbusWriter.EntrarModoEdicionFechaHoraAsync`), que toma el candado
de escritura del registro 26 (sección 4) **y además** activa el modo
edición completo -- Coil 11 (`CoilModificarFechaHora`) a 1 **y** Holding
Register 716 (`RegistroModoEdicionFechaHora`) a 0, sostenidos, sin
apagarlos (`SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync`). Una vez
desbloqueados los campos, "Guardar" llama a `POST /fecha-hora/guardar`
(`GuardarFechaHoraAsync`), que escribe los campos editados y recién ahí
apaga el modo edición (Coil 11 a 0, Registro 716 a 1 --
`SalirModoEdicionFechaHoraAsync`, replica el "OK" físico).

**Por qué v3 y no un pulso corto (v2):** una versión anterior (v2) solo
pulsaba el Coil 11 (sin tocar el 716) justo antes de escribir, en vez de
sostenerlo durante toda la edición -- por una hipótesis de "flanco de
subida" que resultó ser un malentendido: el usuario aclaró que en el
equipo físico real, al apretar "Modificar" el botón cambia a "OK" y se
mantiene así (no un pulso), hasta apretar "OK". v3 corrige esto
escribiendo el par Coil 11 + Registro 716 juntos y sostenidos (la macro
Kinco `modhrfecha.c` liga el texto del botón al 716, no solo al Coil --
ver comentario grande en `SiteRegisterMap.RegistroModoEdicionFechaHora`).
**Confirmado con hardware real: el botón ahora se refleja igual en la app
y en la UTD física** ("Modificar"→"OK" sostenido en ambos lados).

**El valor en sí sigue sin persistir -- confirmado que es 100% un problema
de firmware de la UTD, no de la app.** El mecanismo de escritura funciona
bien (el cambio se ve en la UTD física), pero el PLC lo revierte solo en
1-2 segundos (pisa los registros 699-704 con su reloj real en cada ciclo
de escaneo, mismo síntoma ya descrito arriba sobre la "foto fija").
**Confirmación definitiva:** el usuario probó cambiar Fecha/Hora directo
desde el menú físico de la UTD -- sin la app, sin Modbus, sin ningún paso
nuestro de por medio -- y tampoco se guarda ahí. Esto descarta cualquier
duda de que algo del lado del software (candado, Coil, registro 716)
estuviera interfiriendo: el propio equipo, operado 100% localmente, no
sostiene un cambio de Fecha/Hora. No es algo que se pueda corregir desde
este lado -- ya está comunicado al equipo de firmware de la UTD. El
código del PLC compartido hasta ahora (`MT-151.h`, ver más abajo) no
muestra explícitamente esa lógica; queda pendiente revisar el resto del
programa si el usuario consigue compartirlo, aunque con esta confirmación
de hardware ya no hace falta para saber que no es un problema nuestro.

### 3.2 Datos del sitio
La columna "Dir. Modbus" ya trae el ajuste -1 aplicado (ver nota de offset
arriba) -- coincide con la columna "Dir. HMI UTD (RW)" del manual original.

| Variable | Dir. Modbus (real, -1) | Dir. Modbus (manual original) | Tipo | Observación |
|---|---|---|---|---|
| RFC | 30 | 31 | String 13 car. | 1 carácter por registro de 16 bits |
| NSM | 43 | 44 | String 17 car. | 1 carácter por registro de 16 bits -- confirmado con ModScan real |
| NSUE | 60 | 61 | String 17 car. | 1 carácter por registro de 16 bits |
| NSUT | 77 | 78 | String 17 car. | 1 carácter por registro de 16 bits |
| Latitud | 94 | 95 | String 11 car. | 1 carácter por registro de 16 bits |
| Longitud | 105 | 106 | String 15 car. | 1 carácter por registro de 16 bits |
| Unidad De Verificación | 120 | 121 | 16 bits | Registro de control (ver sección 4) |
| Contraseña UV | 250 | — | 16 bits | No está en el manual del Interrogador (era LW10026, interno, sin dirección) -- dirección conseguida por otro lado, ver nota abajo |

**Contraseña UV -- ACTUALIZACIÓN:** a diferencia de lo que decían
versiones anteriores de este documento, **ya se consiguió una dirección
Modbus confirmada: 250** (fuera del manual del Interrogador). Se probó
primero con 251 (respondía algo, pero no coincidía al escribir un valor
de prueba y releerlo) y después con 250, que sí coincidió -- misma prueba
de escritura+relectura que validó el offset de NSM. Con esto, la
recomendación anterior de "sacar el campo del formulario" queda
**revertida** -- ya tiene sentido mantenerlo, en `SiteRegisterMap.cs` como
cualquier otro campo, ahora que sí sincroniza con algo real y confirmado.

**Contraseña UV es también el PIN del modal "Unidad de Verificación"**
(`VerificacionController` valida contra este mismo campo, no un valor de
config aparte -- ver `Dispositivo.ContrasenaUtdPorDefecto`). Por eso está
marcado `ExcluirDeSondeoPasivo` en `SiteRegisterMap.cs`: una lectura
corrupta de un campo cualquiera se puede descartar (formato inválido,
vacío, etc.), pero un PIN puede ser cualquier número -- no hay forma de
distinguir basura de un valor real, así que el sondeo automático de fondo
(~30s) no lo toca. Solo cambia cuando el usuario guarda explícitamente
desde "Datos del sitio" (escritura + relectura de confirmación), **o**
cuando `SiteConfigModbusIO.VerificarCambioDeContrasenaAsync` ve el mismo
valor distinto dos ciclos seguidos -- para que un cambio hecho directo en
el menú físico de la UTD también se refleje, sin quedar expuesto a un
glitch aislado de un solo ciclo.

**Nota de fiabilidad de la escritura -- RESUELTA.** Escribir 250 de forma
aislada (función 06, función 16, solo un write, incluso con el registro
de control de escritura -- sección 4, dirección 26 -- en 1) nunca
persistía: ACK válido, pero relee 0 al toque. Se descartó una dirección
de escritura separada (260): es un registro libre sin relación real con
la contraseña.

La pista real vino del propio flujo del Interrogador portátil: para
entrar a "Unidad de Verificación" hay que escribir/confirmar la
contraseña VIGENTE antes de poder cambiar nada (sección de "Operación del
Interrogador portátil" del manual). Aplicando esa misma idea a la
escritura de 250 -- **reafirmar el valor actual primero, y recién
después escribir el nuevo** (dos writes en secuencia, no uno) -- la
escritura pasó a persistir de verdad. Confirmado con hardware real,
probando el cambio muchas veces seguidas desde la app: **persiste ~9 de
cada 10 veces**. Implementado en
`SiteConfigModbusIO.EscribirContrasenaUtdAsync`.

La falla ocasional que queda (~1 de cada 10) es el mismo patrón de
"confirma al toque pero revierte poco después" que ya se resolvió para el
resto de los campos (ver sección de reconfirmación más abajo) -- por eso
Contraseña UTD ya **no** está excluida de esa reconfirmación (corta +
demorada en segundo plano): antes se excluía a propósito porque se creía
que la escritura nunca persistía (reconfirmar habría hecho fallar TODO
guardado de "Datos del sitio"), pero ahora que persiste la mayoría de las
veces, tiene sentido tratarla como cualquier otro campo y avisar
honestamente en el raro caso que no se sostenga.

**Nota de tipo de dato string:** el manual especifica "1 carácter por cada
registro de 16 bits" — a diferencia de la convención común de 2 caracteres
ASCII por registro de 16 bits. Respetar esta particularidad tal como está
documentada, no asumir el estándar genérico.

### 3.3 FTP
Mismo ajuste -1 que 3.2.

| Variable | Dir. Modbus (real, -1) | Dir. Modbus (manual original) | Tipo | Observación |
|---|---|---|---|---|
| IP Servidor | 430 | 431 | String, hasta 40 car. | 1 carácter por registro, largo dinámico (ver nota abajo). Sin validación de formato -- acepta cualquier texto |
| Usuario | 148 | 149 | String, hasta 35 car. | 1 carácter por registro, largo dinámico |
| Contraseña | 183 | 184 | String, hasta 15 car. | 1 carácter por registro, largo dinámico |
| Carpeta de almacenamiento | 198 | 199 | String, hasta 40 car. | 1 carácter por registro, largo dinámico |
| Hora envío automático | 238 | 239 | 16 bits | Manual dice "String 11 car." -- error de documentación, ver nota abajo |
| Minuto envío automático | 239 | 240 | 16 bits | Manual dice "String 15 car." -- mismo error |
| RegistroFtpTipoMensaje | 24 | 25 | 16 bits | **CONFIRMADO** con captura del proyecto Kinco (componente Numérico, PLC0:4X:25, Min=1/Max=3) -- 1=UV, 3=Prueba |
| CoilEnvioFtp | 27 | 28 | Bit | **CONFIRMADO** con captura del proyecto Kinco (`BL6`, PLC0:0X:28) y con hardware real -- el botón "Enviar" de la pantalla FTP ya funciona de punta a punta |

**IP del servidor -- ya NO se valida formato.** Antes había una validación
de regex tipo IPv4 (`Ipv4Regex` en `SiteRegisterMap.cs`) que rechazaba
cualquier valor que no pareciera una IP bien formada -- pero eso rompía la
lectura de cambios hechos directo en el equipo físico (un registro
corrupto, el 442, se sumaba siempre al final de una IP corta y la
invalidaba). Se eliminó la validación por completo: el campo acepta
cualquier texto, igual que lo que el equipo puede llegar a tener guardado.

**Envío real de FTP -- CONFIRMADO con hardware real.** El botón "Enviar"
de la pantalla FTP dispara `POST /api/dispositivos/{id}/ftp/enviar`
(`DispararEnvioFtpAsync`), que escribe primero `RegistroFtpTipoMensaje`
y recién después pulsa `CoilEnvioFtp` (true → 300ms → false) -- el orden
importa: escribir el tipo de mensaje después del pulso hacía que el
equipo lo ignorara en pruebas anteriores.

**Escritura de largo dinámico -- corrige un bug real de superposición.**
Antes, guardar un campo de texto siempre escribía el bloque completo
declarado (rellenando con ceros hasta el largo máximo), lo que hacía que
Contraseña (dirección 183, largo 17 → ocupaba 183-199) se superpusiera
con Carpeta (dirección 198, largo 17 → ocupaba 198-214) en las
posiciones 198 y 199. Ahora `EscribirCampoAsync` solo escribe
`min(texto.Length + 1, LongitudRegistros)` registros (el texto más un
terminador, o el bloque completo sin terminador si el texto llega al
techo) -- nunca más de lo necesario, así que dos campos vecinos con
valores normales ya no se pisan sin importar cuánto midan.

**Hora/Minuto envío automático -- CORRECCIÓN confirmada con hardware
real:** el manual dice "String 11 car."/"String 15 car." para estos dos
(copiado por error de Latitud/Longitud, un par de filas arriba en la
misma tabla del manual). En la UTD real son **registros de 16 bits
simples**, igual que en SMS -- confirmado porque la propia pantalla física
de la UTD muestra el valor CRUDO del registro sin decodificar como texto
("48 : 53 hrs" en vez de "0 : 5", que sería el resultado de interpretar
48 y 53 como caracteres ASCII '0' y '5'). Con el largo viejo (11
registros) declarado en `SiteRegisterMap.cs`, guardar la hora pisaba de
paso 11 registros completos, incluido el del minuto (239) -- por eso el
minuto nunca se leía bien. Corregido a `TipoRegistroSitio.UInt16` para
ambos; la dirección (238/239) ya estaba bien, no hacía falta tocarla.

### 3.4 SMS
Mismo ajuste -1 que 3.2.

| Variable | Dir. Modbus (real, -1) | Dir. Modbus (manual original) | Tipo | Observación |
|---|---|---|---|---|
| Número de teléfono | 121 | 122 | String 10 car. | 1 carácter por registro |
| Hora envío automático | 131 | 132 | 16 bits | |
| Minuto envío automático | 132 | 133 | 16 bits | |
| RegistroSmsTipoMensaje | 23 | 24 | 16 bits | Implementado por analogía con FTP (mismo desplazamiento relativo) -- sin captura propia del proyecto Kinco, pero **confirmado funcionando con hardware real** (ver nota abajo) |
| CoilEnvioSms | 25 | 26 | Bit | Mismo caveat de arriba -- por analogía, pero también confirmado funcionando |

**Envío real de SMS -- CONFIRMADO con hardware real (dos formas).** El
botón "Enviar" de la pantalla SMS llama a
`POST /api/dispositivos/{id}/sms/enviar` (`DispararEnvioSmsAsync`, mismo
mecanismo que FTP) en vez de la simulación (`setTimeout`) que había antes.
Además, y más importante, se confirmó el **envío automático programado**:
se cambia/guarda la Hora/Minuto de envío desde la app y la UTD real manda
el SMS sola cuando llega esa hora -- confirma de punta a punta que la
dirección de Hora/Minuto (131/132) y el mecanismo de guardado de la
pantalla SMS funcionan bien contra hardware real, no solo en teoría.

**Pantalla SMS -- le faltaba el botón "Guardar":** Número de
teléfono/Hora/Minuto de envío nunca se podían guardar porque la pantalla
no tenía ningún botón de submit para esos campos (el envío real y el
guardado de configuración son dos acciones distintas). Corregido -- ver
`FichaSms.jsx`.

### 3.5 Alarmas
**Direcciones SIN el ajuste -1, y polaridad CONFIRMADAS con hardware
real** (sesión 2026-09-18) -- a diferencia de 3.2/3.3/3.4. El usuario
forzó dos alarmas reales (Falla CA/Alimentación y Falla Comm Tx Caudal) y
el ciclo de conexión GSM/GPRS del Mobicon, comparando la pantalla física
"Estados/Alarmas" de la UTD contra la pantalla Alarmas de la app al mismo
tiempo -- las 6 coincidieron exactamente, confirmando tanto las
direcciones tal cual el manual (sin -1, mismo patrón que Fecha/Hora y
Medidores) como la polaridad asumida (1 = alarma activa).

| Variable | Dir. Modbus | Dir. HMI UTD | Tipo | Observación |
|---|---|---|---|---|
| Alarma alimentación | 15 | LW.B15.0 | Bit | Confirmado con hardware real (Falla CA) |
| Alarma batería | 15 | LW.B15.1 | Bit | Confirmado con hardware real |
| Alarma comunicación | 15 | LW.B15.2 | Bit | Confirmado con hardware real (Falla Comm Tx Caudal) |
| Alarma GSM | 15 | LW.B15.3 | Bit | Confirmado con hardware real |
| Alarma GPRS | 15 | LW.B15.4 | Bit | Confirmado con hardware real |
| Alarma IHM | 29 | LW.B29.0 | Bit | Confirmado con hardware real |

**Nota:** varias alarmas comparten la misma dirección Modbus (15) pero
distinto bit dentro del registro (`LW.B15.0`, `LW.B15.1`, etc.) — es un
registro de 16 bits usado como bitmask/bandera. Al implementar en NModbus,
leer el registro completo y hacer máscara de bits en el backend, no asumir
que cada alarma tiene su propia dirección independiente.

### 3.6 Medidores (la pantalla "Caudal instantáneo / Totalizado" ya vista)
**Direcciones SIN el ajuste -1** -- se leyeron en pantalla del propio panel
Kinco físico (mostrando "0.00 m3/h" en vivo) confirmando que están bien
tal cual, igual que Fecha/Hora.

| Variable | Dir. Modbus | Dir. HMI UTD | Tipo | Observación |
|---|---|---|---|---|
| Caudal instantáneo | 9 | LW8 | 32 bits | Solo lectura |
| Totalizado | 11 | LW10 | 32 bits | Solo lectura |

**Pendiente:** el manual no especifica el orden de bytes (ABCD/DCBA/BADC/
CDAB, ver sección 6.4) ni si es entero o float32 para estos valores de 32
bits. Dado que en pantalla se ve como "0.00 m3/h" (con decimales), lo más
probable es que sea **float32 IEEE 754**, pero debe validarse empíricamente
comparando el valor crudo leído contra el valor mostrado en pantalla.

### 3.7 Bitácora / Estado USB
**Direcciones CON el ajuste -1, confirmadas con hardware real** (sesión
2026-09-30) -- el manual/proyecto Kinco documentan "Guardar bitácora"=1001
y "Expulsar bitácora"=122, pero igual que Datos del sitio/SMS/FTP (3.2-3.4)
la dirección real de cable es un dígito menos. Se confirmó pulsando cada
coil candidato contra hardware real (endpoint de diagnóstico temporal,
`WriteSingleCoil` true→pausa→false) y mirando la reacción física en la
UTD/Interrogador: el candidato documentado (1001/122) no producía ningún
efecto, el corregido (1000/121) sí -- aparece el loader de "guardando
bitácora" y la USB se expulsa de verdad (los botones desaparecen de la
pantalla física).

La memoria USB en cuestión va en el puerto USB-A del **gabinete de la
UTD**, no en la notebook que corre la app -- ver el componente 4 de
"Componentes" del manual de usuario original. "Estado USB detectada" (BL1/
BL2 en el proyecto Kinco) es una tercera dirección, no documentada en el
manual, que también resultó tener el mismo desfase -1 (Kinco documenta
121, la real es 120).

| Variable | Dir. Modbus real | Dir. documentada (manual/Kinco) | Dir. HMI UTD | Tipo | Observación |
|---|---|---|---|---|---|
| Estado USB detectada | 120 | 121 | LB1... (BL1/BL2) | Coil | Solo lectura -- sondeado cada 3s por el indicador del topbar |
| Guardar bitácora | 1000 | 1001 | LB1000 (SW1) | Coil | Pulso (true→300ms→false), igual patrón que Envío FTP/SMS |
| Expulsar USB | 121 | 122 | LB9154 (SW2) | Coil | Pulso, igual patrón que Guardar bitácora |

**Nota importante:** este hallazgo (-1 en direcciones sacadas del manual o
de capturas del proyecto Kinco, sin importar si dos fuentes independientes
coinciden entre sí) refuerza que **ninguna dirección nueva debería darse
por buena sin probarla contra hardware real** -- el manual y el proyecto
Kinco documentan ambos en la misma convención 1-based/PLC-style (ver
sección 8.3), así que coincidir entre sí no es prueba de que ya estén en
la convención base-0 que espera el maestro Modbus.

### Nota general sobre "registros espejo"
Los registros internos del sistema de la UTD no son accesibles
directamente mediante Modbus. Se implementó un mecanismo de copia de
datos hacia **registros intermedios ("registros espejo")** que sí son
visibles vía Modbus. Esto explica por qué las direcciones Modbus y las
direcciones internas de HMI (`LW`, `RW`, `LB`) son distintas — el mapa de
arriba ya da la dirección Modbus correcta a usar, no la interna.

## 4. Mecanismo de control de escritura — CONFIRMADO y AUTOMATIZADO

**Confirmado con hardware real:** sin este handshake, las escrituras desde
la app se "confirman" al toque (escribe, relee, coincide) pero la UTD las
revierte poco después -- síntoma real observado con RFC/NSM antes de este
hallazgo, y más tarde también con Contraseña UTD. Poniendo el campo de
control en **1**, las escrituras desde la app empiezan a persistir de
verdad.

**Dirección Modbus confirmada: registro 26** (Holding Register, no coil
pese a que la dirección interna del HMI usa el prefijo `LB`). Se encontró
por prueba directa -- no está en el manual del Interrogador ni en la
especificación técnica (esa solo lo muestra como campo visual en la
pantalla "Tipo de dato" de la Figura 5, sin número de dirección, y
`LB9154` que se sospechaba relacionado resultó ser un registro distinto,
"Expulsar bitácora"). Se ubicó haciendo un diff de un rango amplio de
holding registers (0-49) antes y después de mover el toggle físico en el
menú secreto: la posición 26 fue la única que cambió.

- **Valor 0** → la UTD toma el control (escribe hacia el maestro).
- **Valor 1** → el maestro (Interrogador / ahora el backend .NET) toma el
  control, habilitando la escritura de datos hacia la UTD.

**El backend .NET ya lo automatiza** (`SiteConfigModbusIO.EscribirCamposAsync`,
`SiteRegisterMap.RegistroControlEscritura = 26`) replicando el
comportamiento que describe la especificación técnica del Interrogador
("Escritura de datos hacia la UTD" / "Consideraciones de seguridad y
control de acceso"): el Interrogador original prende este candado
automáticamente al entrar a la pantalla protegida por contraseña "Unidad
de Verificación", y lo apaga al salir, dejando el equipo en modo lectura
el resto del tiempo. El backend replica exactamente ese prender/apagar,
pero con el alcance de cada guardado (no de una sesión larga):

1. Escribe el registro 26 en 1 y relee para confirmar. Si no confirma
   (la UTD no cedió el control), aborta ahí mismo -- no tiene sentido
   intentar escribir los campos, se revertirían igual.
2. Escribe y relee cada campo de `SiteRegisterMap.Campos` (RFC, NSM, SMS,
   FTP, etc. -- todos los que tengan valor no nulo, ver comentario de
   `EscribirCampoAsync`).
3. Devuelve el registro 26 a 0 en un `finally`, pase lo que pase (éxito,
   error parcial, o excepción) -- para no dejar el equipo en modo maestro
   permanente por un guardado que falló a mitad de camino.

Ya **no hace falta ningún paso manual en el menú secreto de la UTD** para
que persistan los guardados desde "Datos del sitio"/SMS/FTP -- el técnico
ya no necesita tocar esa pantalla salvo que quiera operar la UTD en modo
local por alguna otra razón.

Además, existe una capa adicional de control de acceso en el flujo humano
actual (menú "Unidad de Verificación" + contraseña) — **ya implementada**:
el modal "Unidad de Verificación" con PIN (`POST /api/verificacion/validar`)
replica ese mismo gate de acceso a la app, sin relación directa con el
registro 26 de arriba (ese PIN es de acceso a la app; el registro 26 es
del protocolo Modbus -- capas distintas, no confundir una con otra).

**Experimento descartado -- dejar el registro 26 "fijo en 1".** Se probó
dejar el candado tomado de forma permanente (en vez de tomar/devolver en
cada guardado) para reducir el toggleo, junto con un rediseño más grande
de auto-guardado por campo (sin botón "Guardar" explícito) en Datos del
sitio/FTP. El usuario pidió revertir todo ese cambio explícitamente
("Regresa el botón de guardar a como estaba, anula lo de la escritura y
guardado automático") -- se volvió al flujo original: candado tomado y
devuelto por cada guardado puntual, con botón "Guardar" gating el envío
del formulario en las tres pantallas (Datos del sitio, FTP, SMS).

**Fecha/Hora usa un flujo distinto, no el de `EscribirCamposAsync` de
arriba.** Es una sesión real de dos pasos (Modificar toma el candado,
Guardar lo devuelve al terminar) en vez de un solo guardado atómico --
necesario para calcar el comportamiento físico real del equipo (ver
sección 3.1 para el detalle completo, incluido el pulso de Coil 11 y el
problema de fondo que sigue sin resolverse).

## 5. Referencia visual para el Front (React) — estructura a replicar

Confirmado con el manual: la estructura de navegación del HMI Kinco
(vista en fotos) se corresponde exactamente con las categorías del mapa de
variables Modbus real:

| Sección (vista en HMI / a replicar en React) | Datos Modbus reales que debe mostrar/editar |
|---|---|
| **Datos del sitio** | RFC, NSM, NSUE, NSUT, Latitud, Longitud, Unidad de Verificación (sección 3.2) |
| **Mensaje (SMS)** | Número de teléfono, hora/minuto de envío automático (sección 3.4) |
| **FTP** | IP servidor, usuario, contraseña, carpeta, hora/minuto de envío (sección 3.3) |
| **Fecha / Hora** | Día, mes, año, hora, minutos, segundos (sección 3.1) — con flujo de edición: modificar → OK → escritura → lectura de confirmación |
| **Alarmas** | Alarma alimentación, batería, comunicación, GSM, GPRS, IHM; guardar/expulsar bitácora (sección 3.5) |
| **Medidores** (vista "ICH" ya fotografiada) | Caudal instantáneo, Totalizado (sección 3.6) |

**Nota:** ahora que existe el mapa de registros real, el detalle interno de
cada sección **ya puede definirse en profundidad cuando se aborde una por
una** — antes era información pendiente, ahora es información disponible,
solo falta implementarla. Se sigue recomendando avanzar sección por
sección, no todas a la vez.

## 6. Stack tecnológico definido

| Capa | Tecnología | Notas |
|---|---|---|
| Frontend | **React** | Dashboard en tiempo real, gráficas, control. Navegación basada en las 6 secciones de la sección 5 |
| Backend | **.NET (ASP.NET Core)** | Elegido por escalabilidad empresarial |
| Comunicación Modbus | **NModbus** | Modbus RTU sobre RS-485 (ver parámetros exactos en sección 2) |
| Tiempo real Front↔Back | **SignalR** | Preferido sobre WebSockets crudos: reconexión automática, fallback, grupos |
| Base de datos | **SQLite** | Vía Entity Framework Core. Se evaluaron Postgres/SQL Server para un despliegue en la nube, pero esa vía se descartó del todo en la versión 5 -- único despliegue vigente es el ejecutable de campo local (ver `EJECUTABLE-CAMPO.md`), así que SQLite es la única base soportada hoy |
| Polling de dispositivos | **BackgroundService (.NET)** | Lee la UTD periódicamente; maneja el handshake de escritura (sección 4) |

### Por qué esta arquitectura (importante para no repetir el error)

Un navegador web **no puede hablar Modbus directamente** (no tiene acceso a
sockets TCP crudos ni puertos seriales por seguridad del navegador). Por eso
es obligatorio un backend intermedio que:
1. Hable Modbus con los dispositivos reales (NModbus)
2. Exponga esos datos al front vía HTTP (REST) y tiempo real (SignalR)

## 7. Modelo de datos sugerido (clave para la escalabilidad)

El mapa de registros Modbus **NO debe hardcodearse en código**. Debe vivir
en la base de datos, para que agregar un nuevo pozo/sitio/dispositivo sea
solo insertar filas, no tocar código. La tabla `RegistroModbus` de abajo
puede poblarse directamente con los valores confirmados en la sección 3.

**El código real (`Models/Dispositivo.cs`) terminó con más campos que
esto** (Rfc/Nsm/Nsue/Nsut/Ftp*/Sms* directo en `Dispositivo`, no solo en
`RegistroModbus`) — el esqueleto de abajo sigue siendo válido como idea
general, no como definición exacta de las clases actuales.

```csharp
public class Dispositivo
{
    public int Id { get; set; }
    public string Nombre { get; set; }        // ej. "Pozo 1 - UTD"
    public TipoConexion Conexion { get; set; } // TCP o RTU (confirmado: RTU)
    public string PuertoSerial { get; set; }   // COM3, /dev/ttyUSB0, etc.
    public int BaudRate { get; set; } = 9600;
    public int DataBits { get; set; } = 8;
    public string Parity { get; set; } = "None";
    public int StopBits { get; set; } = 1;
    public byte SlaveId { get; set; } = 1;
}

public enum TipoTablaModbus
{
    Coil, DiscreteInput, HoldingRegister, InputRegister
}

public enum TipoDatoModbus
{
    UInt16, Int16, UInt32, Int32, Float32, String, Bit
}

public class RegistroModbus
{
    public int Id { get; set; }
    public int DispositivoId { get; set; }
    public string Categoria { get; set; }       // "Fecha y hora", "Datos del sitio", etc.
    public string Nombre { get; set; }          // "Caudal instantáneo"
    public TipoTablaModbus Tabla { get; set; }
    public int Direccion { get; set; }          // dirección Modbus (ver nota de offset, sección 3)
    public TipoDatoModbus TipoDato { get; set; }
    public int? BitIndex { get; set; }           // para banderas tipo LW.B15.0 (alarmas)
    public int? LongitudString { get; set; }      // para strings (13, 17, etc. caracteres)
    public string Unidad { get; set; }           // "m3/h"
    public bool SoloLectura { get; set; }
}

public class LecturaHistorica
{
    public int Id { get; set; }
    public int RegistroModbusId { get; set; }
    public double Valor { get; set; }
    public DateTime Timestamp { get; set; }
}
```

## 8. Fundamentos de Modbus ya validados en pruebas (no repetir investigación)

Todo esto fue estudiado a fondo desde la especificación oficial
(MODBUS Application Protocol Specification V1.1b3) y **probado en la
práctica** con un servidor Python simulado + Ignition + mbpoll:

### 8.1 Las 4 tablas de datos
| Tabla | Tamaño | Acceso | Ejemplo real (proyecto) |
|---|---|---|---|
| Coil | 1 bit | Lectura/Escritura | No identificado en el mapa real |
| Discrete Input | 1 bit | Solo lectura | No identificado en el mapa real |
| Holding Register | 16 bits | Lectura/Escritura | **Confirmado por modscan** (manual, secciones 3.1-3.4): Fecha/hora, Datos del sitio, SMS, FTP |
| Input Register | 16 bits | Solo lectura | Caudal instantáneo, Totalizado -- sin capturas de modscan, sigue sin confirmar |

**Nota:** el manual trae capturas de modscan que confirman función 03
(Holding Register) para Fecha/hora, Datos del sitio, SMS y FTP -- ya
coincide con lo implementado. Para Alarmas y Medidores (Caudal/
Totalizado) no hay captura -- **ojo:** el código (`PlaceholderDeviceSeeder`)
asume Holding Register para ambos, pero este documento originalmente
apuntaba a Input Register para Medidores; ninguna de las dos está
confirmada, hay que probarlo con hardware real antes de confiar en
cualquiera de las dos suposiciones.

### 8.2 Funciones Modbus principales
| Función | Código | Uso |
|---|---|---|
| Read Coils | 01 (0x01) | Leer bits R/W |
| Read Discrete Inputs | 02 (0x02) | Leer bits solo lectura |
| Read Holding Registers | 03 (0x03) | Leer registros R/W |
| Read Input Registers | 04 (0x04) | Leer registros solo lectura |
| Write Single Coil | 05 (0x05) | Escribir 1 bit (`0xFF00`=ON, `0x0000`=OFF) |
| Write Single Register | 06 (0x06) | Escribir 1 registro de 16 bits |
| Write Multiple Coils | 15 (0x0F) | Escribir varios bits de una vez |
| Write Multiple Registers | 16 (0x10) | Escribir varios registros de una vez (útil para strings/32-bit) |

### 8.3 Regla del offset (fuente #1 de bugs en integraciones reales)
> Un dato Modbus numerado como **X** (numeración de aplicación/manual del
> fabricante, base 1) se direcciona en el **PDU real como X-1** (base 0).

**Corregido en la versión 4 de este documento** (ver sección 3 para el
detalle completo): Datos del sitio/SMS/FTP **sí necesitan el ajuste -1**
respecto a la "Dirección Modbus" que documenta el manual -- confirmado con
ModScan sobre hardware real. Fecha/Hora y Medidores, en cambio, se
confirmaron correctos **sin** el ajuste. La regla general de este párrafo
(base 1 → PDU en base 0) sigue siendo válida como concepto -- lo que
cambió es cuál de las dos columnas de la tabla del manual es la que ya
está en base 0.

### 8.4 Big-endian y tipos de dato de 32 bits
- Modbus transmite en **big-endian**: byte más significativo primero.
- Los valores de 32 bits del mapa real (Caudal instantáneo, Totalizado)
  usan 2 registros consecutivos — validar orden de bytes (ABCD/DCBA/BADC/
  CDAB) empíricamente, comparando contra el valor mostrado en pantalla.

### 8.5 Diagrama de validación que sigue todo servidor Modbus
1. ¿Función soportada? → si no, error `ILLEGAL FUNCTION` (0x01)
2. ¿Dirección válida? → si no, error `ILLEGAL DATA ADDRESS` (0x02)
3. ¿Valor válido? → si no, error `ILLEGAL DATA VALUE` (0x03)
4. Ejecutar → si falla, error `SERVER DEVICE FAILURE` (0x04)
5. Responder con dato (éxito) o con excepción (function code + 0x80)

## 9. Manejo de errores (documentado en el manual oficial)

Cuando la comunicación falla (direccionamiento incorrecto, parámetros
seriales distintos, ID Modbus incorrecto, o falla física de cable/RS-485),
el sistema actual muestra: **"PLCxx no response"**. El nuevo backend debe
contemplar un manejo de error equivalente (timeout, reintentos, indicador
de estado de conexión en el front) — buena referencia de UX a replicar o
mejorar en React.

## 10. Dispositivos y hardware identificados

### 10.1 Servidor de pruebas simulado (ya construido, en Python)
Existe un `modbus_servidor.py` funcional (pymodbus 3.7.4) que simula un
tanque con bomba (Coil/Holding/Input Register), útil para practicar el
stack mientras no hay acceso físico a la UTD real. **Nota:** este simulador
usa Modbus TCP; para simular más fielmente el sistema real habría que
adaptarlo a Modbus RTU serial (o usar un simulador de puerto serial
virtual).

### 10.2 RTU Mobicon MT-151 (Inventia) — CONFIRMADO: no relacionado con la UTD
- Tiene puerto Ethernet (Modbus TCP) y 2 puertos seriales: **Port1**
  (terminales de tornillo, RS-232/RS-485) y **Port2** (RJ-12, solo
  RS-232).
- **Rol real (confirmado con el instalador original):** Port1 = maestro
  Modbus hacia medidores de caudal/eléctricos del sitio (equipos aparte,
  sin relación con la UTD). Port2 = esclavo, con la Kinco como maestro
  leyendo esos mismos datos de medidores.
- **No tiene ni expone los datos de la UTD** (RFC, NSM, Fecha/Hora, etc.)
  -- se probó extensamente como puente hacia la UTD (Port1↔Port2 en modo
  Transparent) y funcionó de forma intermitente, pero resultó innecesario:
  la UTD tiene su propio conector de 5 pines (el mismo del Interrogador
  Portátil) directamente accesible, sin pasar por el Mobicon.
- Software oficial de configuración: MTManager (Inventia) — usado durante
  la sesión de diagnóstico, ya no hace falta para la operación normal del
  sistema.

### 10.3 UTD (Unidad Terminal de Datos) — dispositivo Modbus objetivo confirmado
- Implementada mediante HMI Kinco, actúa como **esclavo Modbus RTU**,
  Slave ID = 1.
- Parámetros de comunicación confirmados en sección 2.
- Mapa de registros completo confirmado en sección 3 (con el ajuste -1
  para Datos del sitio/SMS/FTP).
- **Este es el único dispositivo real al que el backend .NET se conecta**
  -- directo, sin pasar por el Mobicon (ver 10.2).
- El handshake de control de escritura (sección 4) hace falta de verdad en
  este equipo -- se activa manualmente en el menú secreto físico de la
  UTD, poniendo el campo de control en 1.

### 10.4 Interrogador Portátil — referencia de comportamiento a replicar
- HMI Kinco portátil, actúa como maestro Modbus RTU.
- Su lógica de operación (lectura inicial, habilitación de escritura vía
  menú + contraseña, handshake de control, lectura de confirmación tras
  escribir) es la referencia funcional que el backend .NET debe replicar
  de forma automatizada y remota.

### 10.5 Paneles HMI Kinco físicos ya fotografiados
- **Kinco GL070**: HMI táctil 7", programable con Kinco DTools v3.3+.
  Es muy probable que sea el hardware físico detrás de la UTD y/o el
  Interrogador Portátil descritos en el manual — pendiente confirmar cuál
  es cuál entre las unidades fotografiadas.
- Estos paneles **no se reprogramarán** — se reemplazan por el nuevo
  sistema, que hablará Modbus RTU directo a la UTD.

### 10.6 Sensor de humedad con Arduino (proyecto de práctica aparte)
Sin relación directa con el sistema de pozos — dispositivo de práctica
personal para validar el stack con hardware propio. Pendiente definir
modelo exacto (ESP32/ESP8266 para TCP directo, o Arduino UNO/Nano +
MAX485 para RTU).

## 11. Entorno de desarrollo ya configurado

- **Mac**: Python 3.13 (vía Homebrew), Java (para Ignition), Git, VS Code.
- **Windows**: Python 3.12, VS Code, Visual Studio Build Tools (C++),
  CMake, mbpoll.exe compilado manualmente (bloqueado actualmente por
  Kaspersky Endpoint Security gestionado por TI institucional — pendiente
  solicitar excepción para el ejecutable o el puerto TCP 502/5020; nota:
  esto era para pruebas Modbus TCP con el simulador — para RTU serial
  contra la UTD real este bloqueo específico no debería aplicar, al no
  ser tráfico de red).
- **Ignition** (SCADA comercial, usado para aprender/prototipar): instalado
  en Mac, con Device Connection Modbus TCP funcional contra el servidor
  Python de pruebas. Sirve como referencia de "qué debe poder hacer" el
  sistema propio, no como parte del stack final.

## 12. Pendientes

Lista corta acá; el detalle vive en `PENDIENTES_INSTALACION.md` (se
actualiza ahí, no acá, para no tener dos fuentes divergiendo con el
tiempo):

1. **Hecho** -- la UTD real responde, conectada directo (sin Mobicon).
   Handshake de control confirmado necesario y resuelto automáticamente
   (sección 4).
2. **Hecho** -- Tabla Modbus de Alarmas y polaridad confirmadas con
   hardware real, sin ajuste (sección 3.5). Medidores también confirmados
   sin ajuste (sección 3.6).
3. **Hecho** -- envío real confirmado con hardware para FTP y SMS,
   incluido el envío automático programado de SMS (se guarda la hora
   desde la app y la UTD lo manda sola).
4. Decidir qué hacer con "Contraseña UV" (sin dirección Modbus documentada,
   queda solo local) -- ver sección 3.2.
5. **Fecha/Hora sigue sin persistir -- CONFIRMADO que es un problema de
   firmware de la UTD, no de la app.** El flujo v3 (Coil 11 + Registro
   716 sostenidos) ya escribe bien y el botón se refleja igual en la app
   y en la UTD física, pero el PLC revierte el valor solo en 1-2s. El
   usuario confirmó que tampoco se guarda editando directo en el menú
   físico de la UTD (sin la app de por medio) -- descarta cualquier duda
   del lado del software. Ya escalado al equipo de firmware de la UTD, no
   hay nada más para ajustar de este lado. Ver sección 3.1.
6. **Misterio sin resolver** -- por qué el offset -1 no predice
   correctamente las direcciones de Minutos/Segundos de Fecha/Hora, a
   diferencia de Día/Mes/Año/Hora que sí lo siguen. Ver sección 3.1.
7. Pendiente conseguir el resto del programa PLC (`MT-151.h` y archivos
   relacionados) para buscar directamente la lógica que pisa los
   registros de Fecha/Hora cada ciclo -- ya no es necesario para saber que
   el problema es del firmware (confirmado con hardware, punto 5), pero
   serviría para entender el porqué exacto si el usuario llega a
   compartirlo.

## 13. Estado de la implementación

El plan de esta sección (crear el backend, el polling, el front, etc.)
ya se ejecutó por completo — ver `EJECUTABLE-CAMPO.md` para cómo correr y
empaquetar el resultado. Lo único que ese plan original no logró prever
(porque dependía de tener el equipo real) es todo lo que quedó en la
sección 12 de arriba.
