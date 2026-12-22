namespace ModbusScada.Api.Models;

// Nombre "amigable" del aprovechamiento (ej. "Pozo 4 - Col. Reforma").
// Metadato puramente local: la UTD no tiene un registro libre para
// guardarlo (ver documentacion/Especificaciones_Interrogador.pdf), así que
// vive en la base de esta notebook. Con otra notebook sale en blanco --
// aceptado así en la reunión donde se definió el campo.
//
// Se indexa por el NSUT (Número de Serie de la Unidad de Transmisión,
// registro 77, ver SiteRegisterMap) del equipo conectado, no por
// Dispositivo.Id: una misma notebook configura varios pozos reconectando el
// cable a UTDs distintas, y cada uno tiene que mostrar su propio nombre (o
// el genérico si es nuevo). Es lo acordado: asociar el nombre al número de
// serie de la UTD, que es la que queda fija en el pozo (el medidor, NSM, se
// puede reemplazar; la Unidad de Verificación se puede repetir entre
// pozos). Si el técnico cambia el NSUT desde la app, el nombre se mueve al
// nuevo (ver DispositivosController.ActualizarDatosSitio).
public class NombrePozo
{
    public string Nsut { get; set; } = string.Empty;
    public string Nombre { get; set; } = string.Empty;
}
