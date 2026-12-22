import { useEffect, useState } from "react";
import { useLocation, useNavigate, useParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { getDispositivo, getDispositivos, getNombrePozo } from "../api";
import { llaveNsut } from "../config/nsut";
import { useModbusHub } from "../hooks/useModbusHub";
import { useEquipoConectado } from "../hooks/useEquipoConectado";
import { ModalVerificacion } from "../components/ModalVerificacion";
import { ModalConexion } from "../components/ModalConexion";
import { CargandoSenal } from "../components/CargandoSenal";
import { Toast } from "../components/Toast";
import { BotonTema } from "../components/layout/BotonTema";
import { IconoSeccion } from "../components/icons/IconoSeccion";
import logo from "../assets/Logo.png";
import "./PantallaSitio.css";

// Pantalla completa que replica la vista "UTD ICH PSI" del panel HMI
// físico (Kinco/ICH): logo, Caudal instantáneo, Totalizado y la Unidad de
// Verificación. Es la pantalla de inicio del sistema (igual que en el
// equipo real) y NO tiene navegación visible al Panel de control — se
// entra únicamente validando el PIN de la Unidad de Verificación. Sin
// :dispositivoId en la URL (ruta "/") muestra el primer dispositivo
// configurado; con :dispositivoId (ruta "/sitio/:id") apunta a uno puntual.
//
// El loader (CargandoSenal) ya NO espera señal real del equipo ni agota un
// timeout largo -- se deja solo de presentación (le gusta visualmente)
// durante un lapso fijo y corto -- SplashTiempoMs -- sin ninguna función de
// espera real detrás. Quien sí espera señal real es el botón "Ingresar" de
// abajo (deshabilitado sin equipoConectado) y el backend al validar el PIN
// (ContrasenaUtd se borra en cada arranque y solo se repuebla con una
// lectura real del equipo -- ver VerificacionController) -- no tiene
// sentido bloquear el splash (que ni siquiera pide el PIN todavía) por lo
// mismo que ya bloquea el paso siguiente.
//
// Mientras no hay señal real del equipo, Caudal/Totalizado se quedan en
// "0.00" y aparece el aviso de "sin conexión" de abajo, en vez de bloquear
// el acceso -- mismo criterio que el resto de la app (nunca tapar todo en
// silencio, ver comentario de Mariam Hernández que operó el equipo real).
const SplashTiempoMs = 3_200;

const NOMBRES_HERO = ["Caudal instantáneo", "Totalizado"];

export function PantallaSitio() {
  const { t } = useTranslation();
  const { dispositivoId } = useParams();
  const navigate = useNavigate();
  const location = useLocation();
  // El panel (App.jsx) manda acá con este motivo cuando se pierde el
  // equipo: se avisa por qué volvió y se salta el splash (no es un
  // arranque, sería una espera de más justo cuando algo falló).
  const vieneDeConexionPerdida = location.state?.motivo === "conexionPerdida";
  const [avisoConexionPerdida, setAvisoConexionPerdida] = useState(vieneDeConexionPerdida);
  const [dispositivo, setDispositivo] = useState(null);
  const [nombrePozo, setNombrePozo] = useState(null);
  const [error, setError] = useState(null);
  const [modalAbierto, setModalAbierto] = useState(false);
  const [modalConexionAbierto, setModalConexionAbierto] = useState(false);
  const [mostrarSplash, setMostrarSplash] = useState(!vieneDeConexionPerdida);

  // Limpiar el motivo del historial: si no, recargar la página volvería a
  // mostrar el aviso.
  useEffect(() => {
    if (vieneDeConexionPerdida) {
      navigate(location.pathname, { replace: true, state: null });
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  const { lecturas, conectado, estadoEquipo } = useModbusHub();
  const equipoConectado = useEquipoConectado(dispositivo ? [dispositivo] : [], lecturas, conectado, estadoEquipo);

  // Splash fijo y corto, sin relación con equipoConectado -- ver
  // SplashTiempoMs arriba.
  useEffect(() => {
    const id = setTimeout(() => setMostrarSplash(false), SplashTiempoMs);
    return () => clearTimeout(id);
  }, []);

  useEffect(() => {
    if (dispositivoId) {
      getDispositivo(dispositivoId)
        .then(setDispositivo)
        .catch(() => setError(t("pantallaSitio.noSeCargoSitio")));
      return;
    }

    getDispositivos()
      .then((lista) => {
        if (lista.length === 0) {
          setError(t("pantallaSitio.sinDispositivos"));
        } else {
          setDispositivo(lista[0]);
        }
      })
      .catch(() => setError(t("pantallaSitio.noSeCargoSitio")));
  }, [dispositivoId, t]);

  // Nombre "amigable" del pozo (ver Models/NombrePozo.cs en el backend):
  // se busca por NSUT (número de serie de la UTD), no por dispositivo.nombre (que es local a ESTA
  // notebook, ver comentario grande arriba) -- así, el título que ve el
  // técnico es el del pozo físico al que está conectado ahora mismo, no el
  // de la última vez que esta notebook se usó en otro lado. dispositivo.nsm
  // es una columna cacheada en la base (igual que NSM/RFC/etc. en Datos del
  // sitio) -- sigue teniendo el último valor confirmado aunque el equipo
  // esté desconectado AHORA. Sin gatear por equipoConectado, un técnico que
  // desconecta la notebook de un pozo y la conecta a uno físicamente
  // distinto seguía viendo el nombre del pozo anterior hasta que el nuevo
  // equipo confirmara su propio NSM -- mismo riesgo que ya se evitó en
  // Datos del sitio (ver camposDesde en FichaSitio.jsx). Si no hay NSM
  // confirmado AHORA MISMO o nadie le puso nombre a este pozo, se cae a
  // dispositivo.nombre como respaldo.
  useEffect(() => {
    const nsut = llaveNsut(dispositivo?.nsut);
    if (!nsut || !equipoConectado) {
      setNombrePozo(null);
      return;
    }
    getNombrePozo(nsut).then(setNombrePozo);
  }, [dispositivo?.nsut, equipoConectado]);

  const registrosHero = dispositivo?.registros.filter((r) => NOMBRES_HERO.includes(r.nombre)) ?? [];

  // Botón a "Conexión" (modal propio, ver ModalConexion.jsx), junto a BotonTema.
  const botonConfigurarConexion = (
    <button
      type="button"
      className="boton-configurar-conexion"
      onClick={() => setModalConexionAbierto(true)}
      title={t("pantallaSitio.configurarConexion")}
      aria-label={t("pantallaSitio.configurarConexion")}
    >
      <IconoSeccion id="enchufe-icon" size={16} />
    </button>
  );

  const modalConexion = modalConexionAbierto && (
    <ModalConexion onClose={() => setModalConexionAbierto(false)} conectado={equipoConectado} />
  );

  if (mostrarSplash) {
    return (
      <div className="pantalla-sitio">
        <CargandoSenal />
      </div>
    );
  }

  return (
    <div className="pantalla-sitio">
      <div className="pantalla-sitio-verificacion">
        <div className="acciones-topbar">
          {botonConfigurarConexion}
          <BotonTema />
        </div>
        <span className="etiqueta-verificacion">{t("pantallaSitio.unidadVerificacion")}</span>
        <button
          className="boton-skew"
          onClick={() => setModalAbierto(true)}
          disabled={!equipoConectado}
          title={!equipoConectado ? t("pantallaSitio.sinConexion") : undefined}
        >
          <span>{t("pantallaSitio.ingresar")}</span>
        </button>
      </div>

      <div className="pantalla-sitio-header">
        <img src={logo} alt="ICH" className="brand-mark" />
        <div className="pantalla-sitio-marca">
          <span className="brand-nombre">ICH</span>
          <h1>{nombrePozo ?? dispositivo?.nombre ?? t("pantallaSitio.cargando")}</h1>
        </div>
      </div>

      {error && <p className="pantalla-sitio-error">{error}</p>}
      {!error && !equipoConectado && (
        <p className="pantalla-sitio-sin-conexion">{t("pantallaSitio.sinConexion")}</p>
      )}

      <div className="pantalla-sitio-stats">
        {registrosHero.map((registro) => {
          // `lecturas` guarda la última lectura recibida y nunca se limpia:
          // sin este gate, al perder el equipo seguía mostrando el último
          // valor (ej. Totalizado 745) junto al aviso de "sin conexión".
          const lectura = equipoConectado ? lecturas[registro.id] : null;
          return (
            <div key={registro.id} className="stat-tile">
              <span className="stat-label">{registro.nombre}</span>
              <span className="stat-valor">
                {(lectura?.valor ?? 0).toFixed(2)}
                <small>{registro.unidad}</small>
              </span>
            </div>
          );
        })}
      </div>

      {modalAbierto && (
        <ModalVerificacion
          onClose={() => setModalAbierto(false)}
          onSuccess={() => navigate("/panel")}
          conectado={equipoConectado}
        />
      )}
      {modalConexion}
      {avisoConexionPerdida && (
        <Toast
          tipo="error"
          mensaje={t("pantallaSitio.conexionPerdida")}
          onCerrar={() => setAvisoConexionPerdida(false)}
        />
      )}
    </div>
  );
}
