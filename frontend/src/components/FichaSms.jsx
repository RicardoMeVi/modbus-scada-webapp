import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { actualizarSms, enviarSms as enviarSmsApi } from "../api";
import { Toast } from "./Toast";
import { IconoSeccion } from "./icons/IconoSeccion";
import { EstadoTarjeta } from "./EstadoTarjeta";
import { useAlarmas, estadoAlarma } from "../hooks/useAlarmas";
import { useAvisarCambiosSinGuardar } from "../context/CambiosSinGuardarContext";

const CLAVES_CAMPOS = ["numero", "horaEnvio", "minutoEnvio", "tipoMensaje"];

function camposDesde(dispositivo, conectado) {
  return {
    numero: conectado ? dispositivo.smsNumero ?? "" : "",
    horaEnvio: conectado ? dispositivo.smsHoraEnvio ?? "" : "",
    minutoEnvio: conectado ? dispositivo.smsMinutoEnvio ?? "" : "",
    tipoMensaje: conectado && dispositivo.smsTipoMensaje ? String(dispositivo.smsTipoMensaje) : "",
  };
}

function camposIguales(a, b) {
  return CLAVES_CAMPOS.every((clave) => String(a[clave] ?? "") === String(b[clave] ?? ""));
}

// Configuración de SMS, igual a la pantalla "SMS" del HMI físico
// (Kinco/ICH): número de teléfono, hora/minuto de envío automático y tipo
// de mensaje (1 = Mensaje de UV, 3 = Mensaje de prueba). Todos menos tipo
// de mensaje tienen registro Modbus real (ver SiteRegisterMap) y se
// escriben al equipo al guardar. GSM/GPRS/IHM son los mismos bits de
// "Alarmas" -- solo lectura, del mismo GET .../alarmas que la pantalla
// Alarmas, para que las dos digan lo mismo.
//
// Igual que FichaFtp/FichaSitio: estos campos son columnas fijas cacheadas
// en la base, no algo que llegue por SignalR. `conectado` es el mismo
// booleano del badge "En línea"/"Desconectado" del topbar (App.jsx) -- se
// reutiliza para que todos los indicadores digan siempre lo mismo.
export function FichaSms({ dispositivo, conectado }) {
  const { t } = useTranslation();
  const alarmas = useAlarmas(dispositivo.id, conectado);
  const [campos, setCampos] = useState(() => camposDesde(dispositivo, conectado));
  const [editando, setEditando] = useState(false);
  const [guardando, setGuardando] = useState(false);
  const [estado, setEstado] = useState(null);
  const [enviando, setEnviando] = useState(false);
  // Ver comentario igual en FichaSitio.jsx.
  const ultimoGuardadoRef = useRef(null);
  useAvisarCambiosSinGuardar(editando);

  useEffect(() => {
    if (editando) return;
    const fresco = camposDesde(dispositivo, conectado);
    if (ultimoGuardadoRef.current && !camposIguales(fresco, ultimoGuardadoRef.current)) {
      return;
    }
    ultimoGuardadoRef.current = null;
    setCampos(fresco);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [dispositivo, conectado, editando]);

  // Para resaltar SOLO el/los campo(s) realmente tocados (no todo el
  // formulario) -- "editando" es un flag único para la ficha entera (sirve
  // para el candado de navegación), pero el resalte visual tiene que ser
  // por campo, comparando contra lo último confirmado por el equipo.
  const original = camposDesde(dispositivo, conectado);
  const esModificado = (clave) => String(campos[clave] ?? "") !== String(original[clave] ?? "");
  const claseCampo = (clave, ...otras) =>
    [esModificado(clave) && "campo-modificado", ...otras].filter(Boolean).join(" ") || undefined;

  const tipoMensajeValido = campos.tipoMensaje === "1" || campos.tipoMensaje === "3";

  // Un teléfono real son 10 dígitos (LADA + número) — menos que eso no sirve.
  const numeroValido = campos.numero.length === 10;
  const numeroInvalido = campos.numero !== "" && !numeroValido;

  const envioCompleto =
    tipoMensajeValido && numeroValido && campos.horaEnvio !== "" && campos.minutoEnvio !== "";

  // El botón "Enviar" confirma que la UTD aceptó el comando por Modbus,
  // pero el SMS de verdad sale recién cuando el Mobicon (el módulo
  // GSM/GPRS del sitio, sin relación con los registros de la UTD -- ver
  // CONTEXTONuevo.md sección 2) termina de conectarse a la red después de
  // prender -- el usuario lo confirmó con hardware real: "enviado" en la
  // app no significa que ya salió. Mientras esas dos tarjetas de abajo no
  // digan "Conectado", deshabilitar el envío para no mandarlo a una cola
  // que puede tardar o perderse sin que la app se entere.
  const gsmConectado = estadoAlarma(alarmas, "gsmConectado") === "ok";
  const gprsConectado = estadoAlarma(alarmas, "gprsConectado") === "ok";
  const radiosListos = gsmConectado && gprsConectado;

  function actualizarCampo(campo, valor) {
    setEditando(true);
    setEstado(null);
    setCampos((prev) => ({ ...prev, [campo]: valor }));
  }

  // Solo dígitos de un teléfono, hasta 10 (LADA + número).
  function actualizarNumero(valor) {
    actualizarCampo("numero", valor.replace(/\D/g, "").slice(0, 10));
  }

  // Formato 24 horas: no deja escribir una hora fuera de 0-23.
  function actualizarHora(valor) {
    const digitos = valor.replace(/\D/g, "");
    actualizarCampo("horaEnvio", digitos === "" ? "" : String(Math.min(23, Number(digitos))));
  }

  // Minutos válidos: 0-59.
  function actualizarMinuto(valor) {
    const digitos = valor.replace(/\D/g, "");
    actualizarCampo("minutoEnvio", digitos === "" ? "" : String(Math.min(59, Number(digitos))));
  }

  // Al salir del campo se completa a 2 dígitos (formato 24h: "11:8" -> "11:08").
  function formatearDosDigitos(campo, valor) {
    if (valor === "") return;
    actualizarCampo(campo, valor.padStart(2, "0"));
  }

  // Escritura real contra el equipo, compartida entre "Guardar" y "Guardar
  // y enviar" -- separada de guardar() de abajo porque este segundo botón
  // la necesita sin el manejo de estado (guardando/toast) propio del botón
  // "Guardar" solo.
  async function guardarCampos() {
    await actualizarSms(dispositivo.id, {
      numero: campos.numero || null,
      horaEnvio: campos.horaEnvio === "" ? null : Number(campos.horaEnvio),
      minutoEnvio: campos.minutoEnvio === "" ? null : Number(campos.minutoEnvio),
      tipoMensaje: campos.tipoMensaje === "" ? null : Number(campos.tipoMensaje),
    });
    ultimoGuardadoRef.current = { ...campos };
    setEditando(false);
  }

  // Real: ya tiene dirección Modbus documentada (Coil EnvioSMS,
  // CONTEXTONuevo.md sección 3.4), aunque -- igual que EnvioFTP -- esa
  // dirección concreta (25) todavía no se probó con hardware real (ver
  // comentario en SiteRegisterMap.CoilEnvioSms). El loader cubre la espera
  // real del pulso al equipo, no un tiempo inventado.
  //
  // "Guardar y enviar" en uno solo: si hay cambios sin guardar (número
  // editado, horario, tipo), los guarda primero -- así el botón de enviar
  // nunca dispara contra un número viejo, sin obligar a un clic aparte en
  // "Guardar" para el caso común de "armo un mensaje de prueba y lo mando".
  async function guardarYEnviar() {
    setEnviando(true);
    setEstado(null);
    try {
      if (editando) {
        try {
          await guardarCampos();
        } catch {
          setEstado("error");
          return;
        }
      }
      await enviarSmsApi(dispositivo.id, Number(campos.tipoMensaje));
      setEstado("enviado");
    } catch {
      // Estado propio (no "error" a secas, ese es el de guardar() más
      // abajo) para poder mostrar un mensaje que diga "envío", no
      // "guardado" -- son dos acciones distintas contra el equipo.
      setEstado("error-envio");
    } finally {
      setEnviando(false);
    }
  }

  async function guardar(e) {
    e.preventDefault();
    setGuardando(true);
    try {
      await guardarCampos();
      setEstado("ok");
    } catch {
      setEstado("error");
    } finally {
      setGuardando(false);
    }
  }

  return (
    <form className="ficha-sitio" onSubmit={guardar}>
      <div className="ficha-sitio-grid">
        <label className="campo-ancho">
          {t("sms.enviarMensajeA")}
          <div className="campo-icono">
            <span className="icono-campo-izq">
              <IconoSeccion id="telefono-icon" size={16} />
            </span>
            <input
              value={campos.numero}
              inputMode="numeric"
              placeholder={t("sms.numeroTelefono")}
              className={claseCampo("numero", numeroInvalido && "campo-invalido")}
              disabled={enviando || guardando}
              onChange={(e) => actualizarNumero(e.target.value)}
            />
          </div>
          {numeroInvalido && <span className="campo-error">{t("sms.numeroInvalido")}</span>}
        </label>

        <label className="campo-ancho">
          {t("sms.horaEnvioAutomatico")}
          <div className="hora-envio">
            <div className="campo-icono campo-icono-chico">
              <span className="icono-campo-izq">
                <IconoSeccion id="reloj-icon" size={14} />
              </span>
              <input
                type="text"
                inputMode="numeric"
                min="0"
                max="23"
                value={campos.horaEnvio}
                className={claseCampo("horaEnvio")}
                disabled={enviando || guardando}
                onChange={(e) => actualizarHora(e.target.value)}
                onBlur={(e) => formatearDosDigitos("horaEnvio", e.target.value)}
              />
            </div>
            <span>:</span>
            <div className="campo-icono campo-icono-chico">
              <span className="icono-campo-izq">
                <IconoSeccion id="reloj-icon" size={14} />
              </span>
              <input
                type="text"
                inputMode="numeric"
                min="0"
                max="59"
                value={campos.minutoEnvio}
                className={claseCampo("minutoEnvio")}
                disabled={enviando || guardando}
                onChange={(e) => actualizarMinuto(e.target.value)}
                onBlur={(e) => formatearDosDigitos("minutoEnvio", e.target.value)}
              />
            </div>
            <span>{t("comun.hrs")}</span>
          </div>
        </label>

        <label className="campo-ancho">
          {t("sms.tipoMensaje")}
          <select
            value={campos.tipoMensaje}
            className={claseCampo("tipoMensaje")}
            disabled={enviando || guardando}
            onChange={(e) => actualizarCampo("tipoMensaje", e.target.value)}
          >
            <option value="">{t("comun.seleccionaTipo")}</option>
            <option value="1">{t("comun.tipoUv")}</option>
            <option value="3">{t("comun.tipoPrueba")}</option>
          </select>
        </label>
      </div>

      <div className="ficha-pie">
        <p className="ficha-sms-leyenda">{t("comun.leyendaTipoMensaje")}</p>

        {!enviando && tipoMensajeValido && (
          <button
            type="button"
            className="ficha-sitio-guardar"
            disabled={!envioCompleto || guardando || !radiosListos}
            title={
              !envioCompleto
                ? t("sms.completaCampos")
                : !radiosListos
                  ? t("sms.esperandoGsmGprs")
                  : undefined
            }
            onClick={guardarYEnviar}
          >
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
              <path d="m22 2-7 20-4-9-9-4Z" />
              <path d="M22 2 11 13" />
            </svg>
            {t("sms.enviarBoton")}
          </button>
        )}
      </div>

      {enviando && (
        <div className="envio-sms-centrado">
          <div className="envio-sms-cargando">
            <div className="sms-envio-loader" />
            <span>{t("sms.enviando")}</span>
          </div>
        </div>
      )}

      <div className="estado-tarjetas">
        <EstadoTarjeta clave="gsmConectado" icono="antena-icon" alarmas={alarmas} label={t("sms.gsm")} />
        <EstadoTarjeta clave="gprsConectado" icono="senal-icon" alarmas={alarmas} label={t("sms.gprs")} />
        <EstadoTarjeta clave="ihm" icono="chip-icon" alarmas={alarmas} label={t("sms.ihm")} />
      </div>

      <div className="ficha-sitio-acciones">
        <button type="submit" className="ficha-sitio-guardar" disabled={guardando || enviando || numeroInvalido}>
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d="M20 6 9 17l-5-5" />
          </svg>
          {guardando ? t("comun.guardando") : t("comun.guardar")}
        </button>
      </div>

      {estado && (
        <Toast
          tipo={estado === "error" || estado === "error-envio" ? "error" : "ok"}
          mensaje={
            estado === "ok"
              ? t("sms.toastGuardadoOk")
              : estado === "enviado"
                ? t("sms.toastEnviado")
                : estado === "error-envio"
                  ? t("sms.toastErrorEnvio")
                  : t("sms.toastError")
          }
          onCerrar={() => setEstado(null)}
        />
      )}
    </form>
  );
}
