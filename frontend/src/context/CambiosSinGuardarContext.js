import { createContext, useContext, useEffect } from "react";

// Ref compartido entre la pantalla activa (cualquier Ficha con campos sin
// guardar) y la navegación del sidebar/"volver al sitio" -- para poder
// preguntar antes de perder cambios al cambiar de pantalla. Es un ref (no
// estado) a propósito: nadie necesita re-renderizar cuando cambia, solo
// consultarlo en el instante exacto en que se intenta navegar (ver
// App.jsx).
export const CambiosSinGuardarContext = createContext(null);

// La llama cada Ficha que tenga su propio "editando" (FichaSitio, FichaFtp,
// FichaSms, FichaFechaHora) para mantener al día el ref de arriba. Se
// resetea a false al desmontar -- si el cambio de pantalla ya ocurrió (un
// guardado exitoso puso editando en false antes de desmontar, o el técnico
// confirmó que quería salir igual), no debe quedar un "true" colgado
// afectando a la próxima pantalla que se monte.
export function useAvisarCambiosSinGuardar(hayCambios) {
  const ref = useContext(CambiosSinGuardarContext);
  useEffect(() => {
    if (!ref) return undefined;
    ref.current = hayCambios;
    return () => {
      ref.current = false;
    };
  }, [ref, hayCambios]);
}
