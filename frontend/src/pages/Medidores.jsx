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

export function Medidores({ lecturas, conectado }) {
  const { t } = useTranslation();
  const { dispositivos, cargando } = useDispositivos();

  const dispositivo = dispositivos[0];

  return (
    <div>
      <EncabezadoPagina titulo={t("medidores.titulo")} dispositivo={dispositivo} conectado={conectado} />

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
                <p className="card-subtitulo">{t("medidores.lecturasTiempoReal")}</p>
                <div className="resumen-grid">
                  {registros.map((registro) => {
                    // Sin equipo: 0.00, no la última lectura guardada (ver PantallaSitio).
                    const lectura = conectado ? lecturas[registro.id] : null;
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
