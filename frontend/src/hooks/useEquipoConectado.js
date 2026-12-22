import { useEffect, useState } from "react";

// "conectado" (websocket con el backend local, ver useModbusHub) es casi
// siempre true, aun con el equipo Modbus totalmente desconectado -- no sirve
// solo para saber si hay señal real. Acá se exige además que haya llegado
// alguna lectura real de algún registro configurado, y que sea reciente:
// `lecturas` se acumula y nunca se limpia, así que sin el chequeo de
// antigüedad una lectura vieja de antes de desconectar el equipo seguía
// marcando "conectado" para siempre. El sondeo de fondo es cada 2.5s (ver
// ModbusPollingService.PollInterval), y el bucle de registros principales
// falla rápido (un solo intento, no reintenta campo por campo) -- con eso,
// 3 ciclos de margen (~7.5s) alcanzan para no parpadear en falso ante un
// glitch de un ciclo, sin la demora de 20s+ que había antes (a pedido: se
// sentía lento para avisar que se perdió la conexión -- conectarse ya era
// casi inmediato, no tenía este umbral).
const UMBRAL_DATO_RECIENTE_MS = 7_000;

// Compartido entre App.jsx (panel: indicador "En línea"/"Desconectado") y
// PantallaSitio.jsx (splash: tapa el PIN con un loader hasta tener señal
// real, para no rechazar un PIN correcto contra un valor todavía no
// confirmado -- ver comentario en PantallaSitio.jsx).
//
// `estadoEquipo` (de useModbusHub): estado calculado por el backend con un
// latido cada 500 ms y el chequeo del puerto COM (ver
// EstadoConexionEquipo.cs) -- detecta la desconexión en ~1-2s. Si ya llegó
// para alguno de estos dispositivos, manda él; el chequeo de antigüedad de
// lecturas de abajo queda como respaldo (ej. dispositivos TCP, que el
// latido no cubre, o los primeros instantes antes del primer aviso).
export function useEquipoConectado(dispositivos, lecturas, conectadoHub, estadoEquipo = {}) {
  // Sin esto, el chequeo de antigüedad de abajo solo se recalcula cuando
  // llega una lectura nueva por SignalR -- si el equipo se desconecta y deja
  // de mandar lecturas, nada dispara un re-render y la última lectura sigue
  // "pareciendo reciente" para siempre (Date.now() no es reactivo solo).
  // Este tick fuerza un re-render cada 5s para que se vuelva a evaluar
  // aunque no llegue nada nuevo.
  const [, forzarTick] = useState(0);
  useEffect(() => {
    const id = setInterval(() => forzarTick((n) => n + 1), 2000);
    return () => clearInterval(id);
  }, []);

  const estadosConocidos = dispositivos.map((d) => estadoEquipo[d.id]).filter((v) => v !== undefined);
  if (estadosConocidos.length > 0) {
    return conectadoHub && estadosConocidos.some(Boolean);
  }

  const hayDatosReales = dispositivos.some((d) =>
    d.registros.some((r) => {
      const lectura = lecturas[r.id];
      if (lectura == null) return false;
      const timestamp = new Date(lectura.timestamp ?? lectura.Timestamp).getTime();
      return Date.now() - timestamp < UMBRAL_DATO_RECIENTE_MS;
    })
  );

  return conectadoHub && hayDatosReales;
}
