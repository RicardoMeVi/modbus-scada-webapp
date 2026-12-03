import { useEffect, useState } from "react";
import { useNavigate, useParams } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { getDispositivo, getDispositivos } from "../api";
import { useModbusHub } from "../hooks/useModbusHub";
import { useEquipoConectado } from "../hooks/useEquipoConectado";
import { ModalVerificacion } from "../components/ModalVerificacion";
import { CargandoSenal } from "../components/CargandoSenal";
import { BotonTema } from "../components/layout/BotonTema";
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
// Mientras no hay señal real del equipo (recién abierta la app, o
// reconectando), se tapa toda la pantalla con CargandoSenal en vez del PIN:
// el backend valida el PIN contra el último valor de Contraseña UTD
// persistido en la base, y si el técnico lo cambió hace poco directo en el
// panel físico de la UTD, ese valor tarda hasta ~10s en confirmarse (ver
// SiteConfigModbusIO.VerificarCambioDeContrasenaAsync, doble confirmación a
// propósito). Sin esta espera, un PIN recién cambiado y objetivamente
// correcto podía rebotar como "incorrecto" contra el valor todavía viejo.
//
// Pero taparla para siempre si nunca llega señal deja al técnico sin
// forma de entrar -- ni siquiera para ir a "Conexión" a diagnosticar el
// puerto (esa pantalla vive adentro del Panel, detrás del PIN). Después
// de esperar TimeoutSinSenalMs sin señal, se muestra la pantalla normal
// igual (con "Ingresar" disponible -- el PIN se valida contra la base,
// no depende de que el equipo esté conectado en ese instante) con un
// aviso de que no hay conexión, en vez de replicar un candado sin
// llave de repuesto. El equipo físico real (Interrogador portátil) hace
// algo parecido: ante una falla de comunicación muestra un mensaje
// explícito en pantalla en vez de bloquear todo en silencio (confirmado
// por Mariam Hernández, que lo operó).
//
// Bajado de 15s a 11s a pedido (se sentía lento) -- punto medio a
// propósito: se mantiene por encima del peor caso de ~10s de la doble
// confirmación de Contraseña UTD de arriba (margen más chico que antes,
// pero sigue ahí) para no reintroducir el bug que ese mecanismo ya había
// resuelto (PIN nuevo y correcto rebotando como "incorrecto" si el loader
// se destapa antes de que la confirmación termine).
const TimeoutSinSenalMs = 11_000;

const NOMBRES_HERO = ["Caudal instantáneo", "Totalizado"];

export function PantallaSitio() {
  const { t } = useTranslation();
  const { dispositivoId } = useParams();
  const navigate = useNavigate();
  const [dispositivo, setDispositivo] = useState(null);
  const [error, setError] = useState(null);
  const [modalAbierto, setModalAbierto] = useState(false);
  const [dejarPasarSinSenal, setDejarPasarSinSenal] = useState(false);
  const { lecturas, conectado } = useModbusHub();
  const equipoConectado = useEquipoConectado(dispositivo ? [dispositivo] : [], lecturas, conectado);

  // Ver comentario grande de arriba (TimeoutSinSenalMs) -- el timer se
  // reinicia cada vez que se pierde la señal, así que si se conecta,
  // se corta, y no vuelve, hay otra ventana completa de espera antes de
  // destaparla de nuevo.
  useEffect(() => {
    if (equipoConectado) {
      setDejarPasarSinSenal(false);
      return;
    }
    const id = setTimeout(() => setDejarPasarSinSenal(true), TimeoutSinSenalMs);
    return () => clearTimeout(id);
  }, [equipoConectado]);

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

  const registrosHero = dispositivo?.registros.filter((r) => NOMBRES_HERO.includes(r.nombre)) ?? [];

  if (!error && !equipoConectado && !dejarPasarSinSenal) {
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
          <BotonTema />
        </div>
        <span className="etiqueta-verificacion">{t("pantallaSitio.unidadVerificacion")}</span>
        <button className="boton-skew" onClick={() => setModalAbierto(true)}>
          <span>{t("pantallaSitio.ingresar")}</span>
        </button>
      </div>

      <div className="pantalla-sitio-header">
        <img src={logo} alt="ICH" className="brand-mark" />
        <div className="pantalla-sitio-marca">
          <span className="brand-nombre">ICH</span>
          <h1>{dispositivo?.nombre ?? t("pantallaSitio.cargando")}</h1>
        </div>
      </div>

      {error && <p className="pantalla-sitio-error">{error}</p>}
      {!error && !equipoConectado && (
        <p className="pantalla-sitio-sin-conexion">{t("pantallaSitio.sinConexion")}</p>
      )}

      <div className="pantalla-sitio-stats">
        {registrosHero.map((registro) => {
          const lectura = lecturas[registro.id];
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
        />
      )}
    </div>
  );
}
