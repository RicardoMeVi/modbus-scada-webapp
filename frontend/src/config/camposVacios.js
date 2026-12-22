// Campos que el técnico tocó y dejó vacíos, cuando el equipo sí tiene un
// valor guardado. Antes se mandaban como "nada" y el backend respondía
// "guardado" sin tocar la UTD: la pantalla quedaba en blanco y el valor
// real reaparecía en la siguiente lectura. Ahora se bloquea el guardado
// con un aviso en el campo (el backend también lo rechaza, ver
// DispositivosController.CamposQueSeVacian).
//
// Si el equipo tampoco tiene valor en ese campo (UTD de fábrica, campo sin
// capturar), no cuenta: ahí no se está borrando nada, y no hace falta
// saber si la UTD es nueva.
export function camposQueSeVacian(campos, originales, camposTocados) {
  const vacio = (valor) => String(valor ?? "").trim() === "";
  return new Set([...camposTocados].filter((clave) => vacio(campos[clave]) && !vacio(originales[clave])));
}
