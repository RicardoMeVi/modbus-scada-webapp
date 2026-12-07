namespace ModbusScada.Api.Models;

// Nombre "amigable" de un pozo (ej. "Pozo 4 - Col. Reforma"), separado de
// Dispositivo.Nombre a propósito: Dispositivo vive en ESTA notebook/base
// local, pero una misma notebook de campo configura varios pozos distintos
// a lo largo del tiempo, reconectando el mismo cable a UTDs físicas
// distintas una por una -- si el nombre viviera solo en Dispositivo, cada
// pozo nuevo pisaría el nombre del anterior, y otra notebook que se conecte
// más adelante al mismo pozo no tendría forma de saber cómo se llama.
//
// Acá se usa Nsm como clave en cambio: es un identificador que SÍ viaja con
// el equipo físico (registro Modbus real, ver SiteRegisterMap), así que
// cualquier notebook que lea el NSM de un pozo puede buscar/guardar su
// nombre acá sin depender de qué instalación lo escribió primero. No se
// usa ningún registro Modbus nuevo para el nombre en sí -- la especificación
// real del Interrogador portátil no tiene uno libre (ver
// documentacion/Especificaciones_Interrogador.pdf, mapa de variables
// completo), así que el nombre queda como metadato puramente local,
// indexado por el NSM que sí es real.
public class NombrePozo
{
    public string Nsm { get; set; } = string.Empty;
    public string Nombre { get; set; } = string.Empty;
}
