import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { modificarFechaHora, guardarFechaHora } from "../api";
import { Toast } from "./Toast";
import { IconoSeccion } from "./icons/IconoSeccion";
import { useAvisarCambiosSinGuardar } from "../context/CambiosSinGuardarContext";

// `nombre` tiene que quedarse en español: es el nombre real del
// RegistroModbus en el backend (ver MockDataSeeder.cs) y se usa para
// emparejar con `registros`/`lecturas`, no es solo texto de UI. `labelKey`
// es lo único que se traduce para mostrar en pantalla.
//
// El `min`/`max` de un <input type="number"> no bloquea nada de verdad (se
// puede tipear o pegar cualquier valor igual, solo cambia las flechitas del
// spinner) -- por eso además se recorta a mano en actualizarCampo. "dia" y
// "anio" son la excepción: no se recortan mientras se tipea, se validan
// como error en su lugar. A "dia" no se le puede aplicar un mínimo (depende
// de mes/año, que pueden no estar completos todavía) y a "anio" un mínimo
// de 4 cifras (2000) rompe la escritura letra por letra -- apenas se
// tipeaba el primer dígito, se recortaba para arriba a "2000" y el resto de
// lo que el usuario seguía escribiendo se le sumaba atrás, terminando
// siempre en 2099. Con solo un tope de longitud (4 dígitos) y validación de
// rango al final, se puede tipear un año de forma normal.
const CAMPOS = [
  { nombre: "Año", labelKey: "fechaHora.anio", clave: "anio", min: 2000, max: 2099, maxDigitos: 4 },
  { nombre: "Hora", labelKey: "fechaHora.hora", clave: "hora", min: 0, max: 23 },
  { nombre: "Mes", labelKey: "fechaHora.mes", clave: "mes", min: 1, max: 12 },
  { nombre: "Minutos", labelKey: "fechaHora.minutos", clave: "minutos", min: 0, max: 59 },
  { nombre: "Día", labelKey: "fechaHora.dia", clave: "dia", min: 1, max: 31 },
  { nombre: "Segundos", labelKey: "fechaHora.segundos", clave: "segundos", min: 0, max: 59 },
];

// Campos que se validan como error al terminar de tipear, en vez de
// recortarse en cada tecla (ver comentario de arriba).
const CAMPOS_SIN_RECORTE = new Set(["dia", "anio"]);

// Máximo día real del mes/año elegidos (28-31), igual que el recorte que ya
// hace el backend simulado (MockModbusPollingService.ConReloj) para no
// terminar con una fecha imposible como 31 de febrero.
function diasEnMes(anio, mes) {
  const anioNum = Number(anio);
  const mesNum = Number(mes);
  if (!anioNum || !mesNum || mesNum < 1 || mesNum > 12) {
    return 31;
  }
  return new Date(anioNum, mesNum, 0).getDate();
}

// Configuración de fecha/hora, igual a la pantalla "Configuración Fecha /
// Hora" del HMI físico (Kinco/ICH): reloj interno de la UTD (sección 3.1 de
// CONTEXTONuevo.md).
//
// EXPERIMENTAL, a pedido: flujo real de DOS pasos, calcado del switch
// físico "Modificar"/"Guardar" de la UTD real (así funciona en el equipo
// del usuario) -- los campos arrancan bloqueados; "Modificar" entra en modo
// edición del lado del equipo (Coil 11 + candado 26, sin escribir ningún
// campo todavía) y recién ahí se desbloquean para editar acá; el mismo
// botón pasa a decir "Guardar" y, al tocarlo, escribe todo lo editado de
// una sola vez y sale del modo edición. Antes cada campo hacía su propio
// ciclo entrar/escribir/salir por separado, aunque se tocaran varios en la
// misma tanda -- esto los junta en una sola sesión, más parecido al flujo
// físico real (ver RealModbusWriter.EntrarModoEdicionFechaHoraAsync/
// GuardarFechaHoraAsync).
export function FichaFechaHora({ registros, lecturas, conectado }) {
  const { t } = useTranslation();
  const registroPorNombre = Object.fromEntries(registros.map((r) => [r.nombre, r]));
  const dispositivoId = registros[0]?.dispositivoId;

  // `editando` ahora ES el modo edición del equipo (Coil 11 prendido) --
  // ya no se activa con cada tecla, solo cuando "Modificar" confirma que
  // el equipo entró en modo edición, y se apaga cuando "Guardar" sale de
  // él (haya salido bien o mal -- el backend sale del modo edición pase lo
  // que pase, ver GuardarFechaHoraAsync).
  const [editando, setEditando] = useState(false);
  useAvisarCambiosSinGuardar(editando);
  const [campos, setCampos] = useState({});
  const [guardando, setGuardando] = useState(false);
  const [estado, setEstado] = useState(null);
  // Input nativo de fecha oculto: el ícono de calendario solo abre el
  // selector del sistema operativo/navegador (showPicker), no se muestra el
  // input en sí -- así no hay que mantener un date picker propio.
  const fechaInputRef = useRef(null);
  // Momento de la última escritura exitosa. Hasta que no llegue por SignalR
  // una lectura posterior a ese momento (la "lectura de confirmación" del
  // flujo real del HMI), se sigue mostrando lo recién guardado en vez de
  // pisarlo con la última lectura en vivo, que puede ser previa a la
  // escritura y "revertir" visualmente el cambio que se acaba de confirmar.
  const ultimaEscrituraRef = useRef(null);

  // Reloj visual, SOLO para "Segundos": confirmado con hardware real
  // (2026-10-13, log de alta resolución) que ese registro sí incrementa de
  // verdad una vez por segundo -- antes se mostraba el dato crudo nomás
  // (sin inventar el paso del tiempo entre lecturas) porque no se sabía si
  // el reloj real de la UTD incrementaba así. Con eso ya confirmado, tiene
  // sentido tiquetear localmente entre una lectura real y la otra en vez
  // de saltar de golpe (ej. 55 a 58) cuando el polling tarda más de un
  // segundo en traer el próximo valor. Minutos/Hora/etc. siguen mostrando
  // el dato crudo tal cual -- a pedido, solo Segundos tiquetea.
  const segundosBaseRef = useRef(null); // { valor, momento }
  const [, forzarRenderReloj] = useState(0);
  // Snapshot de `campos` tomado justo cuando "Modificar" confirma el modo
  // edición -- para resaltar SOLO el/los campo(s) que el técnico realmente
  // tocó durante esta sesión de edición, no los 6 (que se escriben todos
  // juntos por el bloque contiguo, pero eso no significa que el usuario los
  // haya cambiado a todos).
  const valoresAlEntrarRef = useRef(null);
  const esModificado = (clave) =>
    valoresAlEntrarRef.current !== null &&
    String(campos[clave] ?? "") !== String(valoresAlEntrarRef.current[clave] ?? "");

  useEffect(() => {
    if (editando) return;
    const intervalo = setInterval(() => forzarRenderReloj((n) => n + 1), 1000);
    return () => clearInterval(intervalo);
  }, [editando]);

  useEffect(() => {
    if (editando) return;

    const valorReal = {};
    for (const { nombre, clave } of CAMPOS) {
      const registro = registroPorNombre[nombre];
      const lectura = registro ? lecturas[registro.id] : null;
      const timestamp = lectura && new Date(lectura.timestamp ?? lectura.Timestamp);
      const esConfirmacionFresca =
        !ultimaEscrituraRef.current || (timestamp && timestamp >= ultimaEscrituraRef.current);

      if (lectura && esConfirmacionFresca) {
        valorReal[clave] = lectura.valor ?? lectura.Valor;
        // `momento` usa el timestamp con el que el servidor marcó la
        // lectura (cuándo se leyó el registro de verdad), no cuándo llegó
        // al navegador -- usar Date.now() acá hacía que la variación de
        // latencia de red/SignalR (jitter) se metiera en la base del
        // reloj visual, haciendo que a veces "subiera lento" o incluso
        // pareciera retroceder un segundo al resincronizar.
        if (clave === "segundos" && timestamp && !Number.isNaN(timestamp.getTime())) {
          segundosBaseRef.current = { valor: Number(lectura.valor ?? lectura.Valor), momento: timestamp.getTime() };
        }
      }
    }

    setCampos((prev) => ({ ...prev, ...valorReal }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [editando, lecturas]);

  // Valor a mostrar en pantalla: igual a `campos[clave]` para todo excepto
  // Segundos fuera de modo edición, que se calcula sumando los segundos
  // reales transcurridos desde la última lectura confirmada (ver
  // segundosBaseRef arriba). `campos.segundos` en sí no se toca -- sigue
  // siendo el dato crudo, es solo la UI la que interpola.
  function valorMostrado(clave) {
    if (clave !== "segundos" || editando || segundosBaseRef.current === null) {
      return campos[clave] ?? "";
    }
    const transcurridos = Math.floor((Date.now() - segundosBaseRef.current.momento) / 1000);
    return String((segundosBaseRef.current.valor + transcurridos) % 60);
  }

  const maxDia = diasEnMes(campos.anio, campos.mes);
  const diaInvalido = campos.dia !== "" && campos.dia !== undefined && Number(campos.dia) > maxDia;
  const anioInvalido = campos.anio !== "" && campos.anio !== undefined && (Number(campos.anio) < 2000 || Number(campos.anio) > 2099);
  const hayErrores = diaInvalido || anioInvalido;

  function actualizarCampo(clave, valor, min, max, maxDigitos) {
    setEstado(null);

    const digitos = valor.replace(/\D/g, "");
    if (digitos === "") {
      setCampos((prev) => ({ ...prev, [clave]: "" }));
      return;
    }

    if (CAMPOS_SIN_RECORTE.has(clave)) {
      const recortado = maxDigitos ? digitos.slice(0, maxDigitos) : digitos;
      setCampos((prev) => ({ ...prev, [clave]: String(Number(recortado)) }));
      return;
    }

    const numero = Math.min(max, Math.max(min, Number(digitos)));
    setCampos((prev) => ({ ...prev, [clave]: String(numero) }));
  }

  // Al elegir una fecha del selector nativo (formato "YYYY-MM-DD"), llena
  // Día/Mes/Año directo -- son valores ya válidos (el propio calendario no
  // deja elegir un 31 de febrero), no hace falta pasarlos por el recorte.
  function seleccionarFecha(valorFecha) {
    if (!valorFecha) return;
    const [anio, mes, dia] = valorFecha.split("-").map(Number);
    setEstado(null);
    setCampos((prev) => ({ ...prev, anio: String(anio), mes: String(mes), dia: String(dia) }));
  }

  // Paso 1: entra en modo edición del lado del equipo (Coil 11 + candado
  // 26) sin escribir ningún campo -- recién si esto confirma, se
  // desbloquean los inputs.
  async function modificar() {
    if (!dispositivoId) return;
    setGuardando(true);
    setEstado(null);
    try {
      await modificarFechaHora(dispositivoId);
      valoresAlEntrarRef.current = { ...campos };
      setEditando(true);
    } catch {
      setEstado("error");
    } finally {
      setGuardando(false);
    }
  }

  // Paso 2: escribe todos los campos de una sola vez (no solo los que el
  // usuario tocó) y sale del modo edición -- `campos` ya tiene el valor
  // real vigente de los que no se editaron (quedó cargado antes de entrar
  // en modo edición, ver el useEffect de arriba), así que mandar el bloque
  // completo no pisa nada con basura. Se manda así a propósito, no filtrado
  // por edición: el backend (EscribirCamposContiguosAsync) junta Día-
  // Segundos en un solo frame Modbus cuando las direcciones son contiguas
  // -- eso requiere los 6 valores juntos, igual que probablemente hace el
  // Interrogador portátil físico (componente de fecha/hora bindeado como
  // un bloque, no campo por campo).
  //
  // El equipo sale del modo edición pase lo que pase (lo haga bien o no el
  // backend, ver GuardarFechaHoraAsync), así que acá también se vuelve a
  // bloquear los campos sin importar el resultado.
  async function guardar() {
    if (hayErrores || !dispositivoId) return;

    const camposAEnviar = CAMPOS
      .filter(({ clave }) => campos[clave] !== "" && campos[clave] !== undefined)
      .map(({ nombre, clave }) => {
        const registro = registroPorNombre[nombre];
        return registro ? { registroId: registro.id, valor: Number(campos[clave]) } : null;
      })
      .filter(Boolean);

    setGuardando(true);
    setEstado(null);
    try {
      await guardarFechaHora(dispositivoId, camposAEnviar);
      ultimaEscrituraRef.current = new Date();
      setEstado("ok");
    } catch {
      setEstado("error");
    } finally {
      valoresAlEntrarRef.current = null;
      setEditando(false);
      setGuardando(false);
    }
  }

  return (
    <div className="ficha-sitio">
      <div className="ficha-fecha-acciones-top">
        <button
          type="button"
          className="boton-calendario"
          onClick={() => fechaInputRef.current?.showPicker?.()}
          disabled={guardando || !editando}
          aria-label={t("fechaHora.abrirCalendario")}
        >
          <IconoSeccion id="calendar-icon" size={16} />
          {t("fechaHora.usarCalendario")}
        </button>
        {/* Oculto: solo existe para que el botón de arriba dispare el
            selector nativo del sistema y volcar lo elegido en Día/Mes/Año. */}
        <input
          ref={fechaInputRef}
          type="date"
          className="input-fecha-oculto"
          onChange={(e) => seleccionarFecha(e.target.value)}
          tabIndex={-1}
          aria-hidden="true"
        />
      </div>

      <div className="ficha-fecha-grid">
          {CAMPOS.map(({ labelKey, clave, min, max, maxDigitos }) => {
            const invalido = (clave === "dia" && diaInvalido) || (clave === "anio" && anioInvalido);
            const clases = [esModificado(clave) && "campo-modificado", invalido && "campo-invalido"]
              .filter(Boolean)
              .join(" ");
            return (
              <label key={clave}>
                {t(labelKey).toUpperCase()}
                <input
                  type="text"
                  inputMode="numeric"
                  className={clases || undefined}
                  value={valorMostrado(clave)}
                  disabled={guardando || !editando}
                  onChange={(e) => actualizarCampo(clave, e.target.value, min, max, maxDigitos)}
                />
                {clave === "dia" && diaInvalido && (
                  <span className="campo-error">{t("fechaHora.diaInvalido")}</span>
                )}
                {clave === "anio" && anioInvalido && (
                  <span className="campo-error">{t("fechaHora.anioInvalido")}</span>
                )}
              </label>
            );
          })}
      </div>

      <div className="ficha-sitio-acciones">
        <button
          type="button"
          className="ficha-sitio-guardar"
          onClick={editando ? guardar : modificar}
          disabled={guardando || (editando && hayErrores) || !conectado}
          title={editando && hayErrores ? t("fechaHora.diaInvalido") : undefined}
        >
          {guardando ? t("comun.guardando") : editando ? t("comun.guardar") : t("comun.modificar")}
        </button>
      </div>

      {estado && (
        <Toast
          tipo={estado}
          mensaje={estado === "ok" ? t("fechaHora.toastOk") : t("fechaHora.toastError")}
          onCerrar={() => setEstado(null)}
        />
      )}
    </div>
  );
}

export const NOMBRES_FECHA_HORA = CAMPOS.map((c) => c.nombre);
