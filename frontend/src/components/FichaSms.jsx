import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { actualizarSms, enviarSms as enviarSmsApi } from "../api";
import { camposQueSeVacian } from "../config/camposVacios";
import { Toast } from "./Toast";
import { IconoSeccion } from "./icons/IconoSeccion";
import { EstadoTarjeta } from "./EstadoTarjeta";
import { useAlarmas, estadoAlarma } from "../hooks/useAlarmas";
import { useAvisarCambiosSinGuardar } from "../context/CambiosSinGuardarContext";

// Sin "tipoMensaje": nunca viene del equipo ni de la base (ver camposDesde).
const CLAVES_CAMPOS = ["numero", "horaEnvio", "minutoEnvio"];

function camposDesde(dispositivo, conectado) {
  return {
    numero: conectado ? dispositivo.smsNumero ?? "" : "",
    horaEnvio: conectado ? dispositivo.smsHoraEnvio ?? "" : "",
    minutoEnvio: conectado ? dispositivo.smsMinutoEnvio ?? "" : "",
    // Igual que FTP, a propósito NO se recuerda ni se pre-selecciona: en el
    // Interrogador Kinco teclear 1 o 3 en este campo YA disparaba el envío
    // (la UTD lo devuelve a 0 después). Que quede "seteado" en la app se
    // presta a un envío por accidente. Arranca en blanco y se limpia
    // después de enviar.
    tipoMensaje: "",
  };
}

function camposIguales(a, b) {
  return CLAVES_CAMPOS.every((clave) => String(a[clave] ?? "") === String(b[clave] ?? ""));
}

// Nombres reales de columna en Dispositivo (y de los registros Modbus que
// representan, ver SiteRegisterMap) -- es lo que el backend necesita para
// saber qué reescribir en el equipo. "tipoMensaje" queda afuera a
// propósito: el backend lo escribe directo al disparar el envío (ver
// EnviarSms), no como parte de esta config de sitio reconfirmada.
const MAPEO_CAMPOS_BACKEND = {
  numero: "SmsNumero",
  horaEnvio: "SmsHoraEnvio",
  minutoEnvio: "SmsMinutoEnvio",
};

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
  // Qué campos tocó de verdad el técnico -- ver comentario grande junto a
  // esModificado sobre por qué ya no se compara contra `dispositivo`.
  const [camposTocados, setCamposTocados] = useState(() => new Set());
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
    // Elegir el tipo no cuenta como "editando" (ver actualizarCampo), así
    // que este refresco (~10s) no se frena: conservar lo elegido para que
    // no se borre mientras se espera a GSM/GPRS. Solo dura en pantalla.
    setCampos((prev) => ({ ...fresco, tipoMensaje: conectado ? prev.tipoMensaje : "" }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [dispositivo, conectado, editando]);

  // Para resaltar SOLO el/los campo(s) realmente tocados (no todo el
  // formulario) -- "editando" es un flag único para la ficha entera (sirve
  // para el candado de navegación), pero el resalte visual tiene que ser
  // por campo. Antes esto comparaba `campos` contra `dispositivo`
  // (camposDesde(dispositivo, conectado)), pero `dispositivo` es el prop de
  // useDispositivos, que se refresca cada 10s SIN frenarse mientras se
  // edita (solo `campos`, el estado local, se congela -- ver el useEffect
  // de arriba). Cada ~75s el sondeo de fondo (ModbusPollingService) relee
  // toda la config real del equipo y la pisa en la base -- un glitch de
  // bus, o un cambio real hecho en otro lado, podía hacer que un campo que
  // el técnico nunca tocó apareciera como "modificado" frente a esa base
  // que se sigue moviendo, y al guardar el backend reescribía (con el valor
  // viejo) ese campo de más, sumando un punto de falla al guardado
  // todo-o-nada. Por eso ahora se lleva un registro explícito de qué tocó
  // el técnico, no un diff contra algo que no para de cambiar solo.
  const camposVaciados = camposQueSeVacian(campos, camposDesde(dispositivo, conectado), camposTocados);
  const esModificado = (clave) => camposTocados.has(clave);
  const claseCampo = (clave, ...otras) =>
    [esModificado(clave) && "campo-modificado", camposVaciados.has(clave) && "campo-invalido", ...otras].filter(Boolean).join(" ") || undefined;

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
    // "tipoMensaje" no es configuración (no se guarda, solo dice qué
    // mandar en este envío): no se resalta como modificado, no habilita
    // "Guardar" ni dispara el aviso de cambios sin guardar. Igual que FTP.
    if (campo !== "tipoMensaje") {
      setEditando(true);
      setCamposTocados((prev) => (prev.has(campo) ? prev : new Set(prev).add(campo)));
    }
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
      // El tipo de mensaje no se persiste (ver camposDesde).
      tipoMensaje: null,
      // Le dice al backend exactamente qué reescribir en el equipo -- ver
      // comentario grande junto a esModificado sobre por qué ya no se
      // adivina comparando contra la base.
      camposModificados: [...camposTocados].map((clave) => MAPEO_CAMPOS_BACKEND[clave]).filter(Boolean),
    });
    ultimoGuardadoRef.current = { ...campos };
    setEditando(false);
    setCamposTocados(new Set());
  }

  // Real: ya tiene dirección Modbus documentada (Coil EnvioSMS,
  // CONTEXTONuevo.md sección 3.4), aunque -- igual que EnvioFTP -- esa
  // dirección concreta (25) todavía no se probó con hardware real (ver
  // comentario en SiteRegisterMap.CoilEnvioSms). El loader cubre la espera
  // real del pulso al equipo, no un tiempo inventado.
  //
  // "Guardar y enviar" en uno solo: si hay cambios sin guardar (número
  // editado, horario), los guarda primero -- así el botón de enviar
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
      setCampos((prev) => ({ ...prev, tipoMensaje: "" }));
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
          {camposVaciados.has("numero") && <span className="campo-error">{t("comun.campoVacio")}</span>}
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
          {(camposVaciados.has("horaEnvio") || camposVaciados.has("minutoEnvio")) && <span className="campo-error">{t("comun.campoVacio")}</span>}
        </label>

        <label className="campo-ancho">
          {t("sms.tipoMensaje")}
          <select
            value={campos.tipoMensaje}
            className={claseCampo("tipoMensaje", campos.tipoMensaje === "" && "select-placeholder")}
            disabled={enviando || guardando}
            onChange={(e) => {
              actualizarCampo("tipoMensaje", e.target.value);
              // Soltar el foco: el borde azul de :focus se ve igual que el
              // de "campo modificado" y hacía pensar que esto se guarda.
              e.target.blur();
            }}
          >
            <option value="">{t("comun.leyendaTipoMensaje")}</option>
            <option value="1">{t("comun.tipoUv")}</option>
            <option value="3">{t("comun.tipoPrueba")}</option>
          </select>
        </label>
      </div>

      <div className="ficha-pie">
        {!enviando && tipoMensajeValido && (
          <button
            type="button"
            className="ficha-sitio-guardar"
            disabled={!envioCompleto || guardando || !radiosListos || !conectado || camposVaciados.size > 0}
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
        <button type="submit" className="ficha-sitio-guardar" disabled={guardando || enviando || numeroInvalido || !conectado || camposVaciados.size > 0}>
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
