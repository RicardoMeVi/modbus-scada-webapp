import { useCallback, useEffect, useRef, useState } from "react";
import { getDispositivos } from "../api";

const REINTENTO_MS = 3000;

// Datos del sitio/SMS/FTP no llegan por SignalR (a diferencia de
// Fecha/Hora) -- son columnas fijas que el backend actualiza cada ~7.5s
// (ModbusPollingService.CiclosPorLecturaDeSitio) y persiste en la base. Sin
// un refresco periódico acá, la pantalla se congelaba con el snapshot del
// momento en que se abrió, sin enterarse nunca de una lectura más nueva
// (o de que el equipo se desconectó) hasta que el usuario recargara la
// página a mano. Este refresco solo relee la base local (SQLite), no habla
// Modbus -- a diferencia de subir la frecuencia en el backend, achicarlo acá
// no le agrega carga al bus RS-485 compartido, así que se puede ir bajo.
const REFRESCO_MS = 3000;

// Encapsula el fetch + estado de carga que se repiten en todas las
// pantallas del panel (Datos del sitio, SMS, FTP, Fecha/Hora, Alarmas,
// Medidores, Conexión). El backend es un sidecar local embebido en el
// propio ejecutable (ver Program.cs) -- ya no es un servicio en la nube al
// que se pueda perder la conexión, así que un fallo del fetch acá es casi
// siempre el instante de arranque en el que ese proceso todavía no terminó
// de levantar. Por eso no se expone un estado de "error": mientras no haya
// datos se sigue mostrando "Cargando…" y se reintenta solo cada
// REINTENTO_MS hasta conseguirlos, en vez de asustar con un mensaje de
// conexión que ya no aplica a este ejecutable.
export function useDispositivos() {
  const [dispositivos, setDispositivos] = useState([]);
  const [cargando, setCargando] = useState(true);
  const timerRef = useRef(null);

  const cargar = useCallback(() => {
    getDispositivos()
      .then((datos) => {
        setDispositivos(datos);
        setCargando(false);
        timerRef.current = setTimeout(cargar, REFRESCO_MS);
      })
      .catch(() => {
        timerRef.current = setTimeout(cargar, REINTENTO_MS);
      });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    setCargando(true);
    cargar();
    return () => clearTimeout(timerRef.current);
  }, [cargar]);

  return { dispositivos, cargando };
}
