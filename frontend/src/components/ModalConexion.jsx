import { useTranslation } from "react-i18next";
import { useDispositivos } from "../hooks/useDispositivos";
import { IconoSeccion } from "./icons/IconoSeccion";
import { FichaConexion } from "./FichaConexion";
import "./ModalVerificacion.css";
import "./ModalConexion.css";

// "Conexión" (puerto COM) como modal, reusable tanto desde PantallaSitio
// (antes del PIN) como desde dentro del Panel (ver banner "sin conexión"
// en Medidores.jsx) -- a pedido, en vez de una pantalla completa aparte:
// se queda sobre la vista actual, sin navegar a ningún lado. No expone
// nada de "Unidad de Verificación" (NSM/NSUT/contraseñas), solo cómo
// encontrar el equipo (puerto COM), por eso no necesita el PIN.
//
// Mismo estilo "tarjeta" sencillo que ModalVerificacion/ModalConfirmacion
// (ver .tarjeta-modal en ModalVerificacion.css) -- a pedido, para que todos
// los modales de la app compartan una sola identidad visual.
export function ModalConexion({ onClose, conectado }) {
  const { t } = useTranslation();
  const { dispositivos, cargando } = useDispositivos();
  const dispositivo = dispositivos[0];

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="tarjeta-modal" onClick={(e) => e.stopPropagation()}>
        <div className="tarjeta-modal-titulo">
          <IconoSeccion id="enchufe-icon" size={20} />
          <h3>{t("conexion.titulo")}</h3>
          <button type="button" className="tarjeta-modal-cerrar" onClick={onClose} aria-label={t("comun.cerrar")}>
            ✕
          </button>
        </div>

        {cargando && <p className="pendiente">{t("comun.cargando")}</p>}
        {!cargando && !dispositivo && <p className="pendiente">{t("comun.noHayDispositivos")}</p>}
        {dispositivo && <FichaConexion dispositivo={dispositivo} conectado={conectado} />}
      </div>
    </div>
  );
}
