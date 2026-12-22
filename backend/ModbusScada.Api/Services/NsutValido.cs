namespace ModbusScada.Api.Services;

// ¿El NSUT sirve como llave del nombre del aprovechamiento (ver
// Models/NombrePozo.cs)? No se sabe qué trae una UTD de fábrica en ese
// campo, así que todo lo que parezca relleno se trata como "sin NSUT": si
// dos UTDs nuevas llegan con el mismo valor por defecto, no deben
// compartir nombre. Misma regla que frontend/src/config/nsut.js.
//
// No sirve: vacío o solo espacios; sin ninguna letra ni número; un mismo
// carácter repetido ("0000"); una secuencia 1234... o 0123...; textos de
// relleno típicos ("N/A", "SN", "NULL", "PRUEBA"...).
public static class NsutValido
{
    private static readonly HashSet<string> Rellenos = new(StringComparer.Ordinal)
    {
        "NA", "ND", "NE", "SN", "SD", "SIN", "SINNUMERO", "SINDATO", "SINDATOS",
        "NULL", "NULO", "NONE", "NADA", "NINGUNO", "VACIO", "DEFAULT", "DEFECTO",
        "PENDIENTE", "TEMP", "TEMPORAL", "TEST", "PRUEBA", "PRUEBAS", "DEMO",
        "EJEMPLO", "XXX", "NSUT", "UTD", "ABC", "ABCD", "ABCDE",
    };

    private const string Secuencia = "01234567890123456789";

    public static bool EsValido(string? valor)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            return false;
        }

        var alfanumerico = new string(valor.Trim().ToUpperInvariant()
            .Where(c => c is >= '0' and <= '9' or >= 'A' and <= 'Z').ToArray());

        if (alfanumerico.Length == 0 || alfanumerico.Distinct().Count() == 1)
        {
            return false;
        }

        if (alfanumerico.Length >= 3
            && (Secuencia.StartsWith(alfanumerico, StringComparison.Ordinal)
                || Secuencia[1..].StartsWith(alfanumerico, StringComparison.Ordinal)))
        {
            return false;
        }

        return !Rellenos.Contains(alfanumerico);
    }

    // La llave que se usa de verdad: sin espacios a los lados.
    public static string? Llave(string? valor) => EsValido(valor) ? valor!.Trim() : null;
}
