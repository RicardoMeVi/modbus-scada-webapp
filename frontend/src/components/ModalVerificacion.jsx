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
          <input
            type="password"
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
