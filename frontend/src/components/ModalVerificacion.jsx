import { useState } from "react";
import { useTranslation } from "react-i18next";
import { validarPin } from "../api";
import { IconoSeccion } from "./icons/IconoSeccion";
import "./ModalVerificacion.css";

// Replica el flujo del panel HMI físico: al tocar "Unidad de Verificación"
// se abre este modal; Enter (o el botón Validar) valida el PIN contra el
// backend (POST /api/verificacion/validar) y la X cierra sin desbloquear
// nada, volviendo a la pantalla principal de solo lectura. El PIN se
// tipea con el teclado físico (sistema pensado para notebook, no touch).
//
// ContrasenaUtd se borra en cada arranque del backend (ver Program.cs,
// OlvidarContrasenaUtdAlArrancar) y solo se repuebla con una lectura real y
// reciente del equipo (ver SiteConfigModbusIO.VerificarCambioDeContrasenaAsync)
// -- la misma notebook de campo configura pozos distintos en visitas
// distintas, así que un PIN que sobreviviera al cierre de la app sería el
// de OTRO pozo la próxima vez. `conectado` corta acá, en el cliente, el
// caso más obvio (ni siquiera intentar sin conexión real al equipo), pero
// el backend es quien de verdad no deja pasar nada sin esa lectura
// confirmada (mismo criterio que el fix de NombrePozoEditable/PantallaSitio).
export function ModalVerificacion({ onClose, onSuccess, conectado }) {
  const { t } = useTranslation();
  const [valor, setValor] = useState("");
  const [error, setError] = useState(null);
  const [verificando, setVerificando] = useState(false);
  const [mostrar, setMostrar] = useState(false);

  async function confirmar(e) {
    e.preventDefault();
    if (!valor || verificando) return;
    if (!conectado) {
      setError("equipo");
      return;
    }
    setVerificando(true);
    const resultado = await validarPin(valor);
    setVerificando(false);
    if (resultado.ok) {
      onSuccess();
    } else {
      setError(resultado.motivo);
      setValor("");
    }
  }

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="tarjeta-modal" onClick={(e) => e.stopPropagation()}>
        <div className="tarjeta-modal-titulo">
          <IconoSeccion id="candado-icon" size={20} />
          <h3>{t("modal.titulo")}</h3>
          <button type="button" className="tarjeta-modal-cerrar" onClick={onClose} aria-label={t("comun.cerrar")}>
            ✕
          </button>
        </div>

        <form className="modal-body" onSubmit={confirmar}>
          <div className="modal-input-contenedor">
            <input
              type={mostrar ? "text" : "password"}
              className={`modal-input ${error ? "error" : ""}`}
              placeholder={t("modal.placeholder")}
              value={valor}
              onChange={(e) => {
                setError(null);
                setValor(e.target.value);
              }}
              disabled={verificando}
              autoFocus
            />
            <button
              type="button"
              className="boton-ojo"
              onClick={() => setMostrar((v) => !v)}
              aria-label={mostrar ? t("comun.ocultarContrasena") : t("comun.mostrarContrasena")}
            >
              {mostrar ? (
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                  <path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7-10-7-10-7Z" />
                  <circle cx="12" cy="12" r="3" />
                </svg>
              ) : (
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                  <path d="M3 3l18 18" />
                  <path d="M10.6 10.6a3 3 0 0 0 4.24 4.24" />
                  <path d="M9.9 4.24A10.4 10.4 0 0 1 12 4c6.5 0 10 7 10 7a17 17 0 0 1-3.06 3.94M6.1 6.1A17.4 17.4 0 0 0 2 11s3.5 7 10 7a10.4 10.4 0 0 0 4.1-.83" />
                </svg>
              )}
            </button>
          </div>
          {error === "incorrecto" && <p className="modal-error-msg">{t("modal.pinIncorrecto")}</p>}
          {error === "conexion" && <p className="modal-error-msg">{t("modal.sinConexion")}</p>}
          {error === "equipo" && <p className="modal-error-msg">{t("modal.sinConexionEquipo")}</p>}
          {error === "sin_confirmar" && <p className="modal-error-msg">{t("modal.sinConfirmar")}</p>}

          <button type="submit" className="modal-validar" disabled={verificando || !valor}>
            {t("modal.validar")}
          </button>
        </form>
      </div>
    </div>
  );
}
