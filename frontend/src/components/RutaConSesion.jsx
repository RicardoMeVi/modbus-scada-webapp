import { useEffect, useState } from "react";
import { Navigate, useNavigate } from "react-router-dom";
import { EVENTO_SESION_VENCIDA, verificarSesion } from "../api";

// Envuelve al panel: solo se muestra con una sesión abierta con la
// contraseña de la UTD y confirmada por el backend. Antes bastaba con
// escribir http://127.0.0.1:5136/panel para entrar sin contraseña.
export function RutaConSesion({ children }) {
  const navigate = useNavigate();
  const [estado, setEstado] = useState("verificando");

  useEffect(() => {
    let vigente = true;
    verificarSesion().then((ok) => {
      if (vigente) setEstado(ok ? "ok" : "sin_sesion");
    });
    return () => {
      vigente = false;
    };
  }, []);

  // El backend cerró la sesión mientras el panel estaba abierto.
  useEffect(() => {
    const alVencer = () => navigate("/", { replace: true });
    window.addEventListener(EVENTO_SESION_VENCIDA, alVencer);
    return () => window.removeEventListener(EVENTO_SESION_VENCIDA, alVencer);
  }, [navigate]);

  if (estado === "verificando") return null;
  if (estado === "sin_sesion") return <Navigate to="/" replace />;
  return children;
}
