import { useEffect, useState } from "react";
import { getUsbUtd } from "../api";

// Memoria USB en el puerto USB-A de la UTD (no en la notebook) --
// indicador global del topbar (ver IndicadorUsb). Se sondea seguido porque
// insertar/retirar la memoria es una acción física que puede pasar en
// cualquier momento, sin ningún evento que avisarle a React.
const REFRESCO_MS = 3000;

export function useUsb(dispositivoId) {
  const [detectada, setDetectada] = useState(null); // null = sin dato todavía

  useEffect(() => {
    if (!dispositivoId) {
      return;
    }

    let cancelado = false;
    let timerId = null;

    function cargar() {
      getUsbUtd(dispositivoId)
        .then((datos) => {
          if (cancelado) return;
          setDetectada(datos.detectada);
        })
        .catch(() => {
          if (cancelado) return;
          setDetectada(null);
        })
        .finally(() => {
          if (cancelado) return;
          timerId = setTimeout(cargar, REFRESCO_MS);
        });
    }

    cargar();

    return () => {
      cancelado = true;
      clearTimeout(timerId);
    };
  }, [dispositivoId]);

  return detectada;
}
