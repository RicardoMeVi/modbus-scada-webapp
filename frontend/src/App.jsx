import { useEffect, useRef, useState } from "react";
import { Link, useNavigate } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { useModbusHub } from "./hooks/useModbusHub";
import { useDispositivos } from "./hooks/useDispositivos";
import { useEquipoConectado } from "./hooks/useEquipoConectado";
import { salirDeSesion } from "./api";
import { CambiosSinGuardarContext } from "./context/CambiosSinGuardarContext";
import { ModalConfirmacion } from "./components/ModalConfirmacion";
import { Sidebar } from "./components/layout/Sidebar";
import { TopbarLines } from "./components/layout/TopbarLines";
import { BotonTema } from "./components/layout/BotonTema";
import { IndicadorUsb } from "./components/layout/IndicadorUsb";
import { DatosDelSitio } from "./pages/DatosDelSitio";
import { Medidores } from "./pages/Medidores";
import { Mensajes } from "./pages/Mensajes";
import { Ftp } from "./pages/Ftp";
import { FechaHora } from "./pages/FechaHora";
import { Alarmas } from "./pages/Alarmas";
import { SeccionPendiente } from "./pages/SeccionPendiente";
import { ErrorBoundary } from "./components/ErrorBoundary";
import { Toast } from "./components/Toast";
import { SECCIONES } from "./config/sections";
import logo from "./assets/Logo.png";
import "./App.css";

// Mismo valor que Dispositivo.ContrasenaUtdPorDefecto en el backend -- el
// PIN con el que arranca cada sitio nuevo (y también el de fábrica de una
// UTD sellada, sin instalar todavía). Dejarlo así puesto es un problema de
// seguridad real (cualquiera entra a "Unidad de Verificación" probando "1"),
// no solo un dato de ejemplo -- de ahí el aviso de abajo.
const CONTRASENA_UTD_POR_DEFECTO = "1";

function App() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [seccionActiva, setSeccionActiva] = useState(SECCIONES[0].id);
  const { lecturas, conectado, estadoEquipo, avisoNoSostenido, limpiarAvisoNoSostenido } = useModbusHub();
  const { dispositivos } = useDispositivos();
  const seccion = SECCIONES.find((s) => s.id === seccionActiva);

  // Se avisa una sola vez por apertura de la app -- no cada vez que
  // useDispositivos refresca (cada 10s, ver ese hook), para no hacer
  // reaparecer el toast apenas el técnico lo cierra. Si sigue sin
  // cambiarla, se lo vuelve a recordar la próxima vez que abra la app.
  const [avisoContrasenaDefault, setAvisoContrasenaDefault] = useState(false);
  const avisoContrasenaMostradoRef = useRef(false);
  useEffect(() => {
    if (avisoContrasenaMostradoRef.current || dispositivos.length === 0) return;
    if (dispositivos.some((d) => d.contrasenaUtd === CONTRASENA_UTD_POR_DEFECTO)) {
      avisoContrasenaMostradoRef.current = true;
      setAvisoContrasenaDefault(true);
    }
  }, [dispositivos]);

  // "conectado" (websocket con el backend local) es casi siempre true, aun
  // con el equipo Modbus totalmente desconectado -- no sirve para el
  // indicador que ve el técnico. useEquipoConectado exige además una
  // lectura real reciente (ver ese hook para el detalle y el umbral).
  const equipoConectado = useEquipoConectado(dispositivos, lecturas, conectado, estadoEquipo);

  // Al perder el equipo estando en el panel: volver a la pantalla de sitio
  // y cerrar la sesión, para que pida el PIN otra vez contra la UTD que se
  // conecte después (puede ser otro pozo). Solo en la transición
  // conectado -> desconectado: al entrar al panel `equipoConectado`
  // arranca en false hasta el primer dato, y eso no es una desconexión.
  // Sin preguntar por cambios sin guardar: sin equipo no hay cómo
  // guardarlos de todos modos.
  const equipoConectadoAntesRef = useRef(false);
  useEffect(() => {
    const estabaConectado = equipoConectadoAntesRef.current;
    equipoConectadoAntesRef.current = equipoConectado;
    if (estabaConectado && !equipoConectado) {
      hayCambiosSinGuardarRef.current = false;
      salirDeSesion();
      navigate("/", { state: { motivo: "conexionPerdida" } });
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [equipoConectado]);

  // Ref compartido (ver CambiosSinGuardarContext) con la Ficha que esté
  // montada: cada una avisa ahí si tiene campos editados sin guardar. Antes
  // de cambiar de pantalla (sidebar o "volver al sitio"), se consulta acá
  // para preguntar en vez de perder el cambio en silencio.
  const hayCambiosSinGuardarRef = useRef(false);

  // Acción pendiente de confirmar en ModalConfirmacion -- null cuando no
  // hay ningún diálogo abierto. Reemplaza al window.confirm nativo (se veía
  // ajeno al resto de la app) por uno propio, lo que de paso obliga a que
  // esto sea asincrónico (el modal espera el clic del técnico) en vez de
  // devolver un booleano al toque como hacía window.confirm.
  const [accionPendiente, setAccionPendiente] = useState(null);

  function pedirConfirmacionOEjecutar(accion) {
    if (!hayCambiosSinGuardarRef.current) {
      accion();
      return;
    }
    setAccionPendiente(() => accion);
  }

  function manejarSeleccionSidebar(id) {
    pedirConfirmacionOEjecutar(() => setSeccionActiva(id));
  }

  function manejarVolverSitio(e) {
    // Siempre a mano (nunca el Link por su cuenta): así "salirDeSesion" +
    // la navegación quedan atrás del mismo chequeo, sin la asimetría de
    // antes (a veces dejaba pasar el Link, a veces no).
    e.preventDefault();
    pedirConfirmacionOEjecutar(() => {
      salirDeSesion();
      navigate("/");
    });
  }

  function confirmarSalida() {
    hayCambiosSinGuardarRef.current = false;
    const accion = accionPendiente;
    setAccionPendiente(null);
    accion?.();
  }

  function cancelarSalida() {
    setAccionPendiente(null);
  }

  return (
    <CambiosSinGuardarContext.Provider value={hayCambiosSinGuardarRef}>
    <div className="app">
      <header className="topbar">
        <TopbarLines />
        <div className="topbar-izquierda">
          <Link
            to="/"
            className="boton-volver-sitio"
            aria-label={t("comun.volverSitio")}
            onClick={manejarVolverSitio}
          >
            {t("comun.volverSitio")}
          </Link>
          <div className="brand">
            <img src={logo} alt="ICH" className="brand-mark" />
            <div className="brand-text">
              <span className="brand-nombre">ICH</span>
              <h1>{t("comun.panelControl")}</h1>
            </div>
          </div>
        </div>
        <div className="acciones-topbar">
          <IndicadorUsb dispositivo={dispositivos[0]} />
          <BotonTema />
          <span className={`estado-pill ${equipoConectado ? "en-linea" : "desconectado"}`}>
            <span className="estado-dot" />
            {equipoConectado ? t("comun.enLinea") : t("comun.desconectado")}
          </span>
        </div>
      </header>

      <div className="layout">
        <Sidebar activo={seccionActiva} onSeleccionar={manejarSeleccionSidebar} />

        <main className="contenido">
          {/* key=seccionActiva: si una sección se rompió y quedó con el
              boundary activado, cambiar de sección arranca un boundary
              nuevo en vez de arrastrar el error a la siguiente pantalla. */}
          <ErrorBoundary key={seccionActiva}>
            {seccionActiva === "datos-sitio" && <DatosDelSitio conectado={equipoConectado} />}
            {seccionActiva === "medidores" && <Medidores lecturas={lecturas} conectado={equipoConectado} />}
            {seccionActiva === "mensajes" && <Mensajes conectado={equipoConectado} />}
            {seccionActiva === "ftp" && <Ftp conectado={equipoConectado} />}
            {seccionActiva === "fecha-hora" && <FechaHora lecturas={lecturas} conectado={equipoConectado} />}
            {seccionActiva === "alarmas" && <Alarmas conectado={equipoConectado} />}
            {!["datos-sitio", "medidores", "mensajes", "ftp", "fecha-hora", "alarmas"].includes(seccionActiva) && (
              <SeccionPendiente id={seccion?.id} titulo={seccion ? t(seccion.labelKey) : ""} icono={seccion?.icon} />
            )}
          </ErrorBoundary>
        </main>
      </div>

      {/* Llega unos segundos después de un toast de "guardado correctamente"
          -- ver RealSiteConfigWriter.RevisarDespuesAsync: la confirmación
          rápida del guardado no alcanza a detectar todos los reverts, así
          que este es el aviso honesto de que en realidad no se sostuvo. */}
      {avisoNoSostenido && (
        <Toast
          tipo="error"
          mensaje={t("comun.avisoNoSostenido", {
            dispositivo: avisoNoSostenido.dispositivoNombre ?? avisoNoSostenido.DispositivoNombre,
            campos: (avisoNoSostenido.campos ?? avisoNoSostenido.Campos ?? []).join(", "),
          })}
          onCerrar={limpiarAvisoNoSostenido}
        />
      )}

      {/* !avisoNoSostenido: los dos toasts comparten la misma esquina fija
          (Toast.css) -- si coincidieran se superpondrían. El de guardado no
          sostenido es más urgente/accionable, así que gana la prioridad; el
          de la contraseña por defecto vuelve a aparecer solo cuando el otro
          se cierra. */}
      {avisoContrasenaDefault && !avisoNoSostenido && (
        <Toast
          tipo="error"
          mensaje={t("comun.avisoContrasenaDefault")}
          onCerrar={() => setAvisoContrasenaDefault(false)}
        />
      )}

      {accionPendiente && (
        <ModalConfirmacion
          titulo={t("comun.cambiosSinGuardarTitulo")}
          mensaje={t("comun.confirmarSalirSinGuardar", { seccion: seccion ? t(seccion.labelKey) : "" })}
          textoConfirmar={t("comun.salirSinGuardar")}
          onConfirmar={confirmarSalida}
          onCancelar={cancelarSalida}
        />
      )}
    </div>
    </CambiosSinGuardarContext.Provider>
  );
}

export default App;
