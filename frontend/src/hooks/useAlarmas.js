import { useEffect, useState } from "react";
import { getAlarmas } from "../api";

// El backend arma esto reutilizando el último valor ya leído por el
// sondeo de fondo (cada ~2.5s, ver DispositivosController.GetAlarmas) --
// sin un refresco periódico acá, esta pantalla se quedaba con el snapshot
// del momento en que se montó para siempre (una alarma que pasaba de roja
// a verde recién se veía si el usuario cambiaba de pantalla y volvía,
// porque eso remonta el componente y dispara un fetch nuevo).
const REFRESCO_MS = 3000;

// Compartido entre Alarmas (las 6) y las tarjetas de GSM/GPRS/IHM que
// aparecen también en SMS y FTP -- las tres pantallas deben decir lo mismo,
// porque son la misma fuente de datos (GET .../alarmas).
//
// `conectado` es el mismo booleano que ya calcula App.jsx
// (useEquipoConectado) para el badge "En línea"/"Desconectado" del topbar.
// Hace falta acá porque GET .../alarmas devuelve el ÚLTIMO valor leído del
// registro, sin ningún chequeo de antigüedad (ver
// DispositivosController.UltimoValorAsync) -- si el equipo físico se
// desconecta, esa lectura vieja se sigue devolviendo tal cual para
// siempre, así que sin este chequeo las alarmas/GSM/GPRS se quedaban
// mostrando "todo bien"/"Conectado" mucho después de que el equipo dejara
// de responder (reportado por el usuario con hardware real). Mientras
// `conectado` sea false, se devuelve `null` en vez del último valor
// fetcheado -- mismo "sin dato" (neutral) que ya maneja `estadoAlarma` para
// un equipo recién configurado, sin necesidad de un estado nuevo.
export function useAlarmas(dispositivoId, conectado) {
  const [alarmas, setAlarmas] = useState(null);

  useEffect(() => {
    if (!dispositivoId) {
      return;
    }

    let cancelado = false;
    let timerId = null;

    function cargar() {
      getAlarmas(dispositivoId)
        .then((datos) => {
          if (cancelado) return;
          setAlarmas(datos);
          timerId = setTimeout(cargar, REFRESCO_MS);
        })
        .catch(() => {
          if (cancelado) return;
          setAlarmas(null);
          timerId = setTimeout(cargar, REFRESCO_MS);
        });
    }

    cargar();

    return () => {
      cancelado = true;
      clearTimeout(timerId);
    };
  }, [dispositivoId]);

  return conectado ? alarmas : null;
}

// "neutral" es tanto "todavía no llegó respuesta del backend" como "el
// backend respondió pero esta alarma en particular no tiene ninguna lectura
// todavía" (equipo recién configurado o inalcanzable) -- el backend manda
// null en ese segundo caso, y hay que distinguirlo de bit=0 (todo bien): de
// lo contrario "sin dato" y "sin alarma" se ven idénticos (los dos verdes).
export function estadoAlarma(alarmas, clave) {
  const valor = alarmas?.[clave];
  if (valor === null || valor === undefined) {
    return "neutral";
  }
  return valor ? "mal" : "ok";
}

export const CLAVE_TEXTO_ESTADO = { ok: "comun.conectado", mal: "comun.estadoDesconectado", neutral: "comun.sinDato" };
