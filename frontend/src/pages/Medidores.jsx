import { useTranslation } from "react-i18next";
import { useDispositivos } from "../hooks/useDispositivos";
import { IconoSeccion } from "../components/icons/IconoSeccion";
import { CardTextura } from "../components/layout/CardTextura";
import { traducirNombreRegistro } from "../i18n/registros";
import { EncabezadoPagina } from "../components/EncabezadoPagina";

// Sección "Medidores": Caudal instantáneo y Totalizado, solo lectura.
// Es el caso más simple del mapa de registros real (ver CONTEXTONuevo.md,
// secciones 3.6 y 13) — por eso es la primera sección de detalle en
// implementarse.
const NOMBRES_MEDIDORES = ["Caudal instantáneo", "Totalizado"];

export function Medidores({ lecturas, onNavegar }) {
  const { t } = useTranslation();
  const { dispositivos, cargando } = useDispositivos();

  const dispositivo = dispositivos[0];

  // Ver comentario igual en el viejo Dashboard.jsx (ahora retirado, esta
  // pantalla pasó a ser la de inicio): si nunca llegó ninguna lectura
  // real, mostramos un aviso con acceso directo a "Conexión" en vez de
  // dejar que el técnico adivine por qué todo dice "0.00".
  const hayLecturasReales = dispositivo?.registros.some((r) => lecturas[r.id] != null);

  return (
    <div>
      <EncabezadoPagina titulo={t("medidores.titulo")} dispositivo={dispositivo} />

      {dispositivo && !hayLecturasReales && (
        <div className="banner-sin-conexion">
          <span>{t("comun.sinConexionAviso")}</span>
          <button type="button" className="banner-cta" onClick={() => onNavegar("conexion")}>
            {t("comun.sinConexionBoton")}
          </button>
        </div>
      )}

      {cargando && <p className="pendiente">{t("comun.cargando")}</p>}
      {!cargando && dispositivos.length === 0 && (
        <p className="pendiente">{t("comun.noHayDispositivos")}</p>
      )}

      <div className="dispositivos">
        {dispositivos.map((dispositivo) => {
          const registros = dispositivo.registros.filter((r) => NOMBRES_MEDIDORES.includes(r.nombre));
          if (registros.length === 0) return null;

          return (
            <div key={dispositivo.id} className="card">
              <div className="card-header">
                <CardTextura />
                <div className="icono-tarjeta">
                  <IconoSeccion id="medidor-icon" size={24} />
                </div>
                <div>
                  <h3>{t("medidores.titulo")}</h3>
                </div>
              </div>

              <div className="card-body">
                <div className="resumen-grid">
                  {registros.map((registro) => {
                    const lectura = lecturas[registro.id];
                    return (
                      <div key={registro.id} className="resumen-card">
                        <span className="resumen-label">{traducirNombreRegistro(t, registro.nombre)}</span>
                        <span className="resumen-valor">
                          {(lectura?.valor ?? 0).toFixed(2)} {registro.unidad}
                        </span>
                      </div>
                    );
                  })}
                </div>
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
