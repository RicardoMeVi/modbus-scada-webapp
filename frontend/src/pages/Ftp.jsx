import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useDispositivos } from "../hooks/useDispositivos";
import { IconoSeccion } from "../components/icons/IconoSeccion";
import { CardTextura } from "../components/layout/CardTextura";
import { FichaFtp } from "../components/FichaFtp";
import { EncabezadoPagina } from "../components/EncabezadoPagina";

// Configuración de FTP, igual a la pantalla "FTP" del HMI físico
// (Kinco/ICH). Ver CONTEXTONuevo.md, sección 3.4.
export function Ftp({ conectado }) {
  const { t } = useTranslation();
  const { dispositivos, cargando } = useDispositivos();
  // Contenedor dentro del encabezado de la tarjeta donde FichaFtp "porta"
  // (ver ReactDOM.createPortal en FichaFtp.jsx) el botón "Probar conexión"
  // -- a pedido, se movió del cuerpo del formulario a la esquina superior
  // derecha de la tarjeta. Es state (no solo un ref) porque un ref normal
  // sigue siendo null durante el primer render de FichaFtp; con
  // useState como callback ref, el valor llega listo para ese portal en
  // cuanto el <div> del encabezado se monta. Asume un solo dispositivo
  // (como el resto de la app) -- con más de una tarjeta, todas portarían
  // al mismo contenedor.
  const [contenedorAccionesHeader, setContenedorAccionesHeader] = useState(null);

  return (
    <div>
      <EncabezadoPagina titulo={t("ftp.titulo")} dispositivo={dispositivos[0]} conectado={conectado} />

      {cargando && <p className="pendiente">{t("comun.cargando")}</p>}
      {!cargando && dispositivos.length === 0 && (
        <p className="pendiente">{t("comun.noHayDispositivos")}</p>
      )}

      <div className="dispositivos">
        {dispositivos.map((dispositivo) => (
          <div key={dispositivo.id} className="card">
            <div className="card-header">
              <CardTextura />
              <div className="icono-tarjeta">
                <IconoSeccion id="ftp-icon" size={24} />
              </div>
              <div>
                <h3>{t("ftp.titulo")}</h3>
              </div>
              <div className="card-header-acciones" ref={setContenedorAccionesHeader} />
            </div>

            <div className="card-body">
              <FichaFtp
                dispositivo={dispositivo}
                conectado={conectado}
                contenedorAccionesHeader={contenedorAccionesHeader}
              />
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}
