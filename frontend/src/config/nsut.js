// ¿El NSUT sirve como llave del nombre del aprovechamiento? No se sabe qué
// trae una UTD de fábrica en ese campo, así que todo lo que parezca relleno
// se trata como "sin NSUT": si dos UTDs nuevas llegan con el mismo valor
// por defecto, no deben compartir nombre. Misma regla en el backend
// (Services/NsutValido.cs), que es el que decide de verdad.
//
// No sirve:
//   - vacío o solo espacios
//   - sin ninguna letra ni número ("---", "/", "*")
//   - un mismo carácter repetido ("0", "0000", "9999", "XXXX")
//   - una secuencia 1234... o 0123... ("123", "0123456789")
//   - textos de relleno típicos ("N/A", "SN", "SIN", "NULL", "PRUEBA"...)

const RELLENOS = new Set([
  "NA", "ND", "NE", "SN", "SD", "SIN", "SINNUMERO", "SINDATO", "SINDATOS",
  "NULL", "NULO", "NONE", "NADA", "NINGUNO", "VACIO", "DEFAULT", "DEFECTO",
  "PENDIENTE", "TEMP", "TEMPORAL", "TEST", "PRUEBA", "PRUEBAS", "DEMO",
  "EJEMPLO", "XXX", "NSUT", "UTD", "ABC", "ABCD", "ABCDE",
]);

const SECUENCIA = "01234567890123456789";

export function esNsutValido(valor) {
  if (typeof valor !== "string") return false;
  const limpio = valor.trim().toUpperCase();
  if (!limpio) return false;

  const alfanumerico = limpio.replace(/[^0-9A-Z]/g, "");
  if (!alfanumerico) return false;
  if (new Set(alfanumerico).size === 1) return false;
  if (alfanumerico.length >= 3 && (SECUENCIA.startsWith(alfanumerico) || SECUENCIA.slice(1).startsWith(alfanumerico))) {
    return false;
  }
  if (RELLENOS.has(alfanumerico)) return false;
  return true;
}

// La llave que se usa de verdad: sin espacios a los lados, para que
// "15187" y "15187 " no queden como dos pozos distintos.
export function llaveNsut(valor) {
  return esNsutValido(valor) ? valor.trim() : null;
}
