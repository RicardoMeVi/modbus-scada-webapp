import { BotonExportarReporte } from "./BotonExportarReporte";
import { NombrePozoEditable } from "./NombrePozoEditable";

// Fila de título + botón de exportar, repetida en cada pantalla (Dashboard,
// Datos del sitio, SMS, FTP, Fecha/Hora, Alarmas, Medidores) -- así el
// reporte se puede generar sin importar en qué sección esté parado el
// técnico, sin depender de una sola pantalla fija. El título fijo se
// reemplaza por el nombre editable del pozo (ver NombrePozoEditable) en
// cuanto hay un NSM confirmado.
export function EncabezadoPagina({ titulo, dispositivo, conectado }) {
  return (
    <div className="encabezado-pagina">
      <NombrePozoEditable titulo={titulo} dispositivo={dispositivo} conectado={conectado} />
      {dispositivo && <BotonExportarReporte dispositivo={dispositivo} />}
    </div>
  );
}
