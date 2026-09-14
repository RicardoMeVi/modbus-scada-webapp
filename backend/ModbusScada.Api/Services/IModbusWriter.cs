using ModbusScada.Api.Models;

namespace ModbusScada.Api.Services;

public interface IModbusWriter
{
    // Devuelve true si el valor se sostuvo tras una relectura corta, false
    // si el equipo lo revirtió (pasa hoy con Fecha/Hora -- el PLC pisa
    // esos registros con su reloj real, ver RealModbusWriter). El
    // controller usa esto para no responder "guardado OK" cuando en
    // realidad no quedó nada.
    Task<bool> EscribirAsync(Dispositivo dispositivo, RegistroModbus registro, double valor, CancellationToken ct = default);

    // EXPERIMENTAL, a pedido: flujo real de dos pasos para Fecha/Hora,
    // calcado del switch físico "Modificar"/"Guardar" de la UTD real (así
    // funcionaba en el equipo del usuario): primero se entra en modo
    // edición (toma el candado 26 + Coil 11, sin escribir ningún campo
    // todavía -- los campos quedan bloqueados hasta esto), recién ahí se
    // desbloquean los campos en la UI para editar, y GuardarFechaHoraAsync
    // (de abajo) escribe todo junto y sale del modo edición. Antes cada
    // campo editado hacía su propio ciclo entrar/escribir/salir por
    // separado (aunque se tocaran varios en la misma tanda) -- esto lo
    // junta en una sola sesión, más parecido al flujo físico real.
    Task<bool> EntrarModoEdicionFechaHoraAsync(Dispositivo dispositivo, CancellationToken ct = default);

    // Escribe todos los campos editados de una sola sesión (sin volver a
    // tomar/soltar el candado por cada uno) y recién al final sale del modo
    // edición -- ver EntrarModoEdicionFechaHoraAsync. Devuelve qué
    // registros no se sostuvieron tras la relectura de confirmación (vacío
    // = todos quedaron bien).
    Task<IReadOnlyList<string>> GuardarFechaHoraAsync(
        Dispositivo dispositivo, IReadOnlyList<(RegistroModbus Registro, double Valor)> cambios, CancellationToken ct = default);
}
