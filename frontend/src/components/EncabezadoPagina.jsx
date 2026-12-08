import { BotonExportarReporte } from "./BotonExportarReporte";
import { NombrePozoEditable } from "./NombrePozoEditable";

// Fila de título + botón de exportar, repetida en cada pantalla (Dashboard,
// Datos del sitio, SMS, FTP, Fecha/Hora, Alarmas, Medidores) -- así el
// reporte se puede generar sin importar en qué sección esté parado el
// técnico, sin depender de una sola pantalla fija. En vez del título de
// la sección va el nombre editable del pozo, o el rótulo genérico "UTD ICH
// PSI" mientras no tenga nombre (ver NombrePozoEditable).
export function EncabezadoPagina({ dispositivo, conectado }) {
  return (
    <div className="encabezado-pagina">
      <NombrePozoEditable dispositivo={dispositivo} conectado={conectado} />
      {dispositivo && <BotonExportarReporte dispositivo={dispositivo} />}
    </div>
  );
}
