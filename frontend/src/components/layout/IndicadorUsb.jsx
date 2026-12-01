import { useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { useTranslation } from "react-i18next";
import { useUsb } from "../../hooks/useUsb";
import { guardarBitacoraUtd, expulsarUsbUtd } from "../../api";
import { Toast } from "../Toast";

// Indicador global de memoria USB en el puerto USB-A de la UTD (no en la
// notebook -- ver comentario grande en SiteRegisterMap.CoilEstadoUsbUtd:
// confirmado contra el proyecto Kinco real del Interrogador Portátil que
// ese puerto está en el gabinete de la UTD, y que "detectar"/"guardar" son
// lecturas/escrituras Modbus, no algo local). Vive en el topbar, visible
// desde cualquier pantalla, igual que el Interrogador físico no obligaba a
// entrar a ningún menú en particular para usar estos dos botones.
//
// El menú se renderiza en un portal a document.body -- el topbar tiene
// "overflow: hidden" (por las líneas decorativas de fondo, TopbarLines),
// así que un dropdown "absolute" adentro suyo queda recortado/invisible.
export function IndicadorUsb({ dispositivo }) {
  const { t } = useTranslation();
  const detectada = useUsb(dispositivo?.id);
  const [abierto, setAbierto] = useState(false);
  const [posicion, setPosicion] = useState(null);
  const [ocupado, setOcupado] = useState(false);
  const [mensaje, setMensaje] = useState(null); // { tipo, texto }
  const botonRef = useRef(null);
  const menuRef = useRef(null);

  function alternar() {
    if (!abierto && botonRef.current) {
      const rect = botonRef.current.getBoundingClientRect();
      setPosicion({ top: rect.bottom + 8, right: window.innerWidth - rect.right });
    }
    setAbierto((v) => !v);
  }

  useEffect(() => {
    if (!abierto) return;
    function alClickearFuera(e) {
      if (
        botonRef.current && !botonRef.current.contains(e.target) &&
        menuRef.current && !menuRef.current.contains(e.target)
      ) {
        setAbierto(false);
      }
    }
    document.addEventListener("mousedown", alClickearFuera);
    return () => document.removeEventListener("mousedown", alClickearFuera);
  }, [abierto]);

  async function guardar() {
    if (!dispositivo) return;
    setOcupado(true);
    try {
      await guardarBitacoraUtd(dispositivo.id);
      setMensaje({ tipo: "ok", texto: t("usb.guardadoOk") });
      setAbierto(false);
    } catch {
      setMensaje({ tipo: "error", texto: t("usb.guardadoError") });
    } finally {
      setOcupado(false);
    }
  }

  async function expulsar() {
    if (!dispositivo) return;
    setOcupado(true);
    try {
      await expulsarUsbUtd(dispositivo.id);
      setMensaje({ tipo: "ok", texto: t("usb.expulsadoOk") });
      setAbierto(false);
    } catch {
      setMensaje({ tipo: "error", texto: t("usb.expulsadoError") });
    } finally {
      setOcupado(false);
    }
  }

  const etiqueta = detectada === true ? t("usb.detectada") : detectada === false ? t("usb.sinDetectar") : t("usb.sinDato");
  const clasePill = detectada === true ? "en-linea" : detectada === false ? "neutral" : "neutral";

  return (
    <div className="indicador-usb">
      <button
        ref={botonRef}
        type="button"
        className={`estado-pill usb-pill ${clasePill}`}
        onClick={alternar}
      >
        <span className="estado-dot" />
        {etiqueta}
        <svg width="14" height="14" viewBox="0 0 20 20" aria-hidden="true">
          <use href="/icons.svg#usb-icon" />
        </svg>
      </button>

      {abierto && posicion && createPortal(
        <div ref={menuRef} className="usb-menu" style={{ top: posicion.top, right: posicion.right }}>
          <div className="usb-menu-titulo">{etiqueta}</div>
          {detectada ? (
            <>
              <button type="button" className="usb-menu-item" onClick={guardar} disabled={ocupado || !dispositivo}>
                <svg width="16" height="16" viewBox="0 0 20 20" aria-hidden="true">
                  <use href="/icons.svg#usb-icon" />
                </svg>
                {t("usb.guardarBitacora")}
              </button>
              <button type="button" className="usb-menu-item" onClick={expulsar} disabled={ocupado || !dispositivo}>
                <svg width="16" height="16" viewBox="0 0 20 20" aria-hidden="true">
                  <use href="/icons.svg#expulsar-icon" />
                </svg>
                {t("usb.expulsar")}
              </button>
            </>
          ) : (
            <p className="usb-menu-vacio">{t("usb.sinMemoria")}</p>
          )}
        </div>,
        document.body
      )}

      {mensaje && (
        <Toast tipo={mensaje.tipo} mensaje={mensaje.texto} onCerrar={() => setMensaje(null)} />
      )}
    </div>
  );
}
