import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { getNombrePozo, guardarNombrePozo } from "../api";
import { llaveNsut } from "../config/nsut";

// Reemplaza el <h2> fijo de EncabezadoPagina por el nombre "amigable" del
// pozo (ver Models/NombrePozo.cs en el backend) -- se reutiliza en todas
// las pantallas del panel (Medidores, Datos del sitio, SMS, FTP,
// Fecha/Hora, Alarmas) en vez de repetir el campo en cada una. Sin NSUT
// confirmado no hay dónde guardar el nombre (se indexa por él, no por
// dispositivo.id, para que viaje con el equipo físico -- ver FichaSitio),
// así que en ese caso se muestra "UTD ICH PSI" y no es editable.
//
// dispositivo.nsut es una columna cacheada en la base (igual que NSM/RFC/etc.
// en Datos del sitio): sigue teniendo el último valor confirmado aunque el
// equipo esté desconectado AHORA. Por eso también se exige `conectado` acá
// -- sin esto, un técnico que desconecta la notebook de un pozo y la
// conecta a uno físicamente distinto seguía viendo (y podía sobrescribir)
// el nombre del pozo anterior hasta que el equipo nuevo confirmara su
// propio NSUT (ver PantallaSitio.jsx, mismo bug reportado ahí primero).
export function NombrePozoEditable({ dispositivo, conectado }) {
  const { t } = useTranslation();
  const [nombre, setNombre] = useState(null);
  const [editando, setEditando] = useState(false);
  const [valor, setValor] = useState("");
  const inputRef = useRef(null);

  // llaveNsut: un NSUT de relleno (vacío, "0000", "N/A"...) cuenta como
  // "sin NSUT" -- ver config/nsut.js.
  const nsut = conectado ? llaveNsut(dispositivo?.nsut) : null;

  useEffect(() => {
    if (!nsut) {
      setNombre(null);
      return;
    }
    getNombrePozo(nsut).then(setNombre);
  }, [nsut]);

  useEffect(() => {
    if (editando) inputRef.current?.focus();
  }, [editando]);

  // Sin NSM confirmado no hay dónde guardar el nombre todavía -- en vez del
  // título fijo de la sección (que ya se repite como encabezado de la
  // tarjeta de abajo) se muestra "UTD ICH PSI", el mismo rótulo genérico
  // que tenía el HMI físico (Kinco) antes de que existiera este campo, con
  // el lápiz deshabilitado para dejar claro que la función existe pero
  // todavía no se puede usar.
  if (!nsut) {
    return (
      <span className="nombre-pozo-editable sin-nsut" title={t("aprovechamiento.sinNsut")}>
        <h2>{t("aprovechamiento.sinNombre")}</h2>
        <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M12 20h9" />
          <path d="M16.5 3.5a2.121 2.121 0 0 1 3 3L7 19l-4 1 1-4Z" />
        </svg>
      </span>
    );
  }

  if (editando) {
    return (
      <form
        className="nombre-pozo-editable editando"
        onSubmit={async (e) => {
          e.preventDefault();
          const limpio = valor.trim();
          setEditando(false);
          if (!limpio || limpio === nombre) return;
          const anterior = nombre;
          setNombre(limpio);
          try {
            await guardarNombrePozo(nsut, limpio);
          } catch {
            setNombre(anterior);
          }
        }}
      >
        <input
          ref={inputRef}
          value={valor}
          placeholder={t("aprovechamiento.placeholder")}
          onChange={(e) => setValor(e.target.value)}
          onBlur={() => setEditando(false)}
        />
        <span className="nombre-pozo-opcional" title={t("aprovechamiento.opcional")}>
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <circle cx="12" cy="12" r="10" />
            <line x1="12" y1="16" x2="12" y2="11" />
            <line x1="12" y1="8" x2="12.01" y2="8" />
          </svg>
          {t("aprovechamiento.opcional")}
        </span>
      </form>
    );
  }

  return (
    <button
      type="button"
      className="nombre-pozo-editable"
      onClick={() => {
        setValor(nombre ?? "");
        setEditando(true);
      }}
      title={t("aprovechamiento.editar")}
    >
      {/* Sin nombre guardado todavía: el mismo rótulo genérico que sin
          NSUT ("UTD ICH PSI"), no el título de la sección. Ese título ya
          se repite en el encabezado de la tarjeta de abajo, y lo acordado
          es que aquí vaya el nombre del pozo o el genérico. */}
      <h2>{nombre ?? t("aprovechamiento.sinNombre")}</h2>
      <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
        <path d="M12 20h9" />
        <path d="M16.5 3.5a2.121 2.121 0 0 1 3 3L7 19l-4 1 1-4Z" />
      </svg>
    </button>
  );
}
