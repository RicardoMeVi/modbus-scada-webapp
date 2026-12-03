// Ícono de advertencia originalmente adaptado de un diseño de Uiverse.io
// por Ab01faz101 (https://uiverse.io/Ab01faz101/splendid-bulldog-26, MIT) --
// a pedido, la estructura de la tarjeta se rehizo para calcar el mockup que
// pidió el usuario (ícono chico junto al título, en vez de ícono grande a
// la izquierda), pero el SVG del triángulo de alerta es el mismo.
import { useTranslation } from "react-i18next";
import "./ModalVerificacion.css";
import "./ModalConfirmacion.css";

// Reemplaza window.confirm() con algo que respeta el estilo visual de la
// app -- a pedido: el diálogo nativo del navegador se ve ajeno al resto de
// la interfaz. Se usa hoy desde App.jsx para preguntar antes de perder
// cambios sin guardar al cambiar de pantalla.
export function ModalConfirmacion({ titulo, mensaje, textoConfirmar, onConfirmar, onCancelar }) {
  const { t } = useTranslation();

  return (
    <div className="modal-overlay" onClick={onCancelar}>
      <div className="tarjeta-aviso" onClick={(e) => e.stopPropagation()}>
        <div className="tarjeta-aviso-titulo">
          <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
            <path
              fillRule="evenodd"
              d="M9.401 3.003c1.155-2 4.043-2 5.197 0l7.355 12.748c1.154 2-.29 4.5-2.599 4.5H4.645c-2.309 0-3.752-2.5-2.598-4.5L9.4 3.003ZM12 8.25a.75.75 0 0 1 .75.75v3.75a.75.75 0 0 1-1.5 0V9a.75.75 0 0 1 .75-.75Zm0 8.25a.75.75 0 1 0 0-1.5.75.75 0 0 0 0 1.5Z"
              clipRule="evenodd"
            />
          </svg>
          <h3>{titulo}</h3>
        </div>
        <p className="tarjeta-aviso-mensaje">{mensaje}</p>
        <div className="modal-confirmacion-acciones">
          <button type="button" className="modal-confirmacion-cancelar" onClick={onCancelar}>
            {t("comun.cancelar")}
          </button>
          <button type="button" className="modal-confirmacion-confirmar" onClick={onConfirmar}>
            {textoConfirmar}
          </button>
        </div>
      </div>
    </div>
  );
}
