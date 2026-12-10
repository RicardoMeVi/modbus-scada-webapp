import axios from "axios";

export const API_BASE_URL = import.meta.env.VITE_API_BASE_URL ?? "http://localhost:5000";

// Timeout explícito: sin esto, si el backend no responde (reiniciando,
// caído, etc.) un pedido puede quedar colgado indefinidamente y la UI
// parece "congelada" (ver ModalVerificacion, que deshabilita el form
// mientras espera).
export const api = axios.create({ baseURL: API_BASE_URL, timeout: 8000 });

export function getDispositivos() {
  return api.get("/api/dispositivos").then((res) => res.data);
}

export function getDispositivo(id) {
  return api.get(`/api/dispositivos/${id}`).then((res) => res.data);
}

export function escribirValor(dispositivoId, registroId, valor) {
  return api.post(`/api/dispositivos/${dispositivoId}/registros/${registroId}/valor`, { valor });
}


const TIMEOUT_FECHA_HORA = 20000;

export function modificarFechaHora(dispositivoId) {
  return api.post(`/api/dispositivos/${dispositivoId}/fecha-hora/modificar`, null, { timeout: TIMEOUT_FECHA_HORA });
}

export function guardarFechaHora(dispositivoId, campos) {
  return api.post(`/api/dispositivos/${dispositivoId}/fecha-hora/guardar`, { campos }, { timeout: TIMEOUT_FECHA_HORA });
}

// Datos de identificación del sitio (NSM, NSUE, NSUT, RFC, Unidad de
// verificación, Contraseña UTD, coordenadas). Todo o nada: el backend solo
// persiste si el equipo real confirmó la escritura -- si no, esto tira (el
// backend responde 502) y no se guardó nada, ni siquiera local.
export function actualizarDatosSitio(dispositivoId, datos) {
  return api.put(`/api/dispositivos/${dispositivoId}/datos-sitio`, datos);
}

// Configuración de SMS (número de teléfono, hora/minuto de envío
// automático, tipo de mensaje). Mismo todo-o-nada que actualizarDatosSitio.
export function actualizarSms(dispositivoId, datos) {
  return api.put(`/api/dispositivos/${dispositivoId}/sms`, datos);
}

// Dispara un envío de SMS real y ahora (Coil EnvioSMS + registro de tipo
// de mensaje) -- distinto de actualizarSms de arriba, que guarda la
// configuración. No hay nada que persistir acá, solo escrituras al
// equipo. `tipoMensaje`: 1 (UV) o 3 (Prueba).
export function enviarSms(dispositivoId, tipoMensaje) {
  return api.post(`/api/dispositivos/${dispositivoId}/sms/enviar`, { tipoMensaje });
}

// Configuración de FTP (IP servidor, usuario, contraseña, carpeta,
// hora/minuto de envío automático, tipo de mensaje). Mismo todo-o-nada.
export function actualizarFtp(dispositivoId, datos) {
  return api.put(`/api/dispositivos/${dispositivoId}/ftp`, datos);
}

// Dispara un envío de FTP real y ahora (Coil EnvioFTP + registro de tipo
// de mensaje) -- distinto de actualizarFtp de arriba, que guarda la
// configuración. No hay nada que persistir acá, solo escrituras al
// equipo. `tipoMensaje`: 1 (UV) o 3 (Prueba).
export function enviarFtp(dispositivoId, tipoMensaje) {
  return api.post(`/api/dispositivos/${dispositivoId}/ftp/enviar`, { tipoMensaje });
}

// Prueba de conectividad FTP hecha por el backend, independiente del UTD
// (ver FtpConexionProbador.cs): prueba lo tecleado en el formulario, no lo
// último guardado. No confirma que un envío real desde el UTD vaya a
// funcionar -- solo descarta errores de tecleo en IP/usuario/contraseña.
export function probarFtp(dispositivoId, { ipServidor, usuario, contrasena }) {
  return api
    .post(`/api/dispositivos/${dispositivoId}/ftp/probar`, { ipServidor, usuario, contrasena }, { timeout: 10000 })
    .then((res) => res.data);
}

// Estado de alarmas (registro 15 bits 0-4 + registro 29 bit 0 del equipo
// real, o su equivalente simulado en modo mock) — ver GetAlarmas en
// DispositivosController.
export function getAlarmas(dispositivoId) {
  return api.get(`/api/dispositivos/${dispositivoId}/alarmas`).then((res) => res.data);
}

// "Foto" del sitio (configuración + últimas lecturas + alarmas) para
// exportar como constancia -- ver GetReporte en DispositivosController.
export function getReporte(dispositivoId) {
  return api.get(`/api/dispositivos/${dispositivoId}/reporte`).then((res) => res.data);
}

// Memoria USB conectada al puerto USB-A de la UTD (no a la notebook) --
// indicador global del topbar. Ver DispositivosController.GetUsbUtd/
// SiteRegisterMap.CoilEstadoUsbUtd para el detalle de cómo se confirmó
// contra el proyecto Kinco real del Interrogador Portátil.
export function getUsbUtd(dispositivoId) {
  return api.get(`/api/dispositivos/${dispositivoId}/usb`).then((res) => res.data);
}

export function guardarBitacoraUtd(dispositivoId) {
  return api.post(`/api/dispositivos/${dispositivoId}/usb/guardar-bitacora`);
}

export function expulsarUsbUtd(dispositivoId) {
  return api.post(`/api/dispositivos/${dispositivoId}/usb/expulsar`);
}

// Configuración de conexión Modbus RTU del equipo real (puerto serial).
export function actualizarConexion(dispositivoId, datos) {
  return api.put(`/api/dispositivos/${dispositivoId}/conexion`, datos);
}

// Nombre "amigable" de un pozo (ver Models/NombrePozo.cs), indexado por NSM
// -- no por dispositivoId -- para que viaje con el equipo físico en vez de
// quedar atado a la notebook que lo configuró primero. Puramente local,
// sin ninguna escritura Modbus detrás.
export function getNombrePozo(nsm) {
  return api
    .get(`/api/nombrespozo/${encodeURIComponent(nsm)}`)
    .then((res) => res.data.nombre)
    .catch(() => null);
}

export function guardarNombrePozo(nsm, nombre) {
  return api.put(`/api/nombrespozo/${encodeURIComponent(nsm)}`, { nombre });
}

// Puertos COM que Windows ve conectados ahora -- respaldo manual si la
// detección automática no encuentra el equipo.
export function getPuertosDisponibles() {
  return api.get("/api/dispositivos/puertos-disponibles").then((res) => res.data);
}

// Prueba cada puerto COM disponible con una lectura Modbus real hasta
// encontrar el equipo -- puede tardar varios segundos, de ahí el timeout
// mayor al del cliente axios por defecto.
export function detectarPuerto(dispositivoId) {
  return api
    .post(`/api/dispositivos/${dispositivoId}/detectar-puerto`, null, { timeout: 20000 })
    .then((res) => res.data);
}


// Timeout propio, más largo que el default (8s) -- igual que Fecha/Hora:
// validar el PIN hace una escritura+relectura real por Modbus
// (IniciarSesionEscrituraAsync, con reintento) para tomar el candado de
// sesión, no es solo una consulta a la base local. Confirmado con hardware
// real que puede tardar varios segundos si hay contención con el sondeo de
// fondo -- con el timeout default eso cortaba la conexión y mostraba "no
// se pudo conectar con el backend" aunque el backend estuviera respondiendo
// bien (solo lento en ESE pedido puntual).
const TIMEOUT_VALIDAR_PIN = 20000;

export function validarPin(pin) {
  return api
    .post("/api/verificacion/validar", { pin }, { timeout: TIMEOUT_VALIDAR_PIN })
    .then(() => ({ ok: true }))
    .catch((error) => ({
      ok: false,
      motivo: error.response?.data?.motivo ?? (error.response ? "incorrecto" : "conexion"),
    }));
}

// Suelta el candado de escritura que validarPin dejó sostenido para toda
// la sesión (ver VerificacionController.Salir). Se llama al volver a la
// pantalla de inicio -- best-effort, nunca bloquea la navegación si falla
// (el backend igual lo suelta como respaldo al cerrar la app).
export function salirDeSesion() {
  return api.post("/api/verificacion/salir").catch(() => {});
}

// Coincide con el orden del enum TipoTablaModbus en el backend.
export const TABLA_MODBUS = {
  COIL: 0,
  DISCRETE_INPUT: 1,
  HOLDING_REGISTER: 2,
  INPUT_REGISTER: 3,
};
