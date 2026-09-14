using System.Net.Sockets;
using ModbusScada.Api.Models;
using ModbusScada.Api.Services.Modbus;
using NModbus;

namespace ModbusScada.Api.Services;

public class RealModbusWriter : IModbusWriter
{
    // El PLC de la UTD revierte un cambio de Fecha/Hora en ~1-2s (pisa
    // esos registros con su reloj real, ver EscribirConControlAsync). Se
    // relee después de esta espera para saber si el valor se sostuvo y no
    // responder "guardado OK" cuando en realidad no quedó nada.
    private static readonly TimeSpan EsperaConfirmacion = TimeSpan.FromMilliseconds(1500);

    private readonly ModbusFactory _modbusFactory = new();
    private readonly IModbusConnectionFactory _connectionFactory;
    private readonly ILogger<RealModbusWriter> _logger;

    public RealModbusWriter(IModbusConnectionFactory connectionFactory, ILogger<RealModbusWriter> logger)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    public async Task<bool> EscribirAsync(Dispositivo dispositivo, RegistroModbus registro, double valor, CancellationToken ct = default)
    {
        // Ver comentario en IModbusConnectionFactory.BloquearAsync: sin
        // esto, esta escritura (que llega por HTTP, en cualquier momento)
        // podía entrelazarse en el cable con el sondeo de fondo que
        // corre cada 5s.
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo,
            master => EscribirConControlAsync(master, dispositivo, registro, valor), ct);
    }

    // v3 EN PRUEBA -- primer paso del flujo de dos pasos para Fecha/Hora.
    // Toma el candado de escritura (registro 26) y AHORA TAMBIÉN activa el
    // modo edición completo (Coil 11 a 1 + Registro 716 a 0, ver
    // SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync), sostenido -- no
    // se apaga hasta que se llame a GuardarFechaHoraAsync.
    //
    // Por qué el cambio (v2 -> v3): el usuario reportó que en el equipo
    // FÍSICO real, al apretar "Modificar" el botón cambia a "OK" y se
    // QUEDA así (sostenido) hasta que se aprieta "OK" -- recién ahí vuelve
    // a "Modificar". v2 (más abajo en el historial) no tocaba el Coil acá
    // -- solo lo pulsaba pegado a la escritura en Guardar -- así que el
    // panel físico nunca mostraba "OK" al apretar Modificar desde la app,
    // contradiciendo el comportamiento real. La hipótesis del "flanco"
    // (v2: hace falta un 0→1 fresco pegado a la escritura, sostenerlo
    // antes no sirve) se había probado ÚNICAMENTE escribiendo el Coil 11
    // solo, sin el Registro 716 -- que según la macro Kinco
    // (`modhrfecha.c`) es el que de verdad decide qué texto mostrar y si
    // los campos están desbloqueados (ver comentario grande en
    // `SiteRegisterMap.RegistroModoEdicionFechaHora`). v3 prueba escribir
    // los dos juntos y sostenidos, replicando exactamente lo que hace el
    // switch físico "Modificar"/"Guardar". El `using` de acá abajo suelta
    // nada más el candado LOCAL del puerto serial (para que el sondeo de
    // fondo pueda seguir leyendo mientras el usuario edita en el
    // navegador) -- el registro 26 (y ahora también Coil 11/716) quedan
    // así en el EQUIPO hasta que GuardarFechaHoraAsync los devuelva. Si el
    // usuario nunca llega a guardar, queda así hasta el próximo Modificar/
    // guardado puntual -- mismo trade-off ya documentado para el candado
    // por pantalla que se probó antes.
    public async Task<bool> EntrarModoEdicionFechaHoraAsync(Dispositivo dispositivo, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo, async master =>
        {
            var tomoControl = await SiteConfigModbusIO.TomarControlEscrituraAsync(master, dispositivo, _logger);
            if (!tomoControl)
            {
                return false;
            }

            await SiteConfigModbusIO.EntrarModoEdicionFechaHoraAsync(master, dispositivo, _logger);
            return true;
        }, ct);
    }

    // v3 EN PRUEBA -- segundo paso. Escribe TODOS los campos editados de
    // una sesión (sin volver a tomar el candado 26, ya está tomado, ni
    // pulsar el Coil 11, ya está sostenido en 1 desde
    // EntrarModoEdicionFechaHoraAsync). Al final, sale del modo edición
    // (Coil 11 a 0 + registro 716 a 1 -- SalirModoEdicionFechaHoraAsync,
    // replica el "OK" físico) y suelta el candado. Devuelve los nombres de
    // los campos que NO se sostuvieron tras la relectura (vacío = todos
    // bien; en pruebas anteriores contra la UTD real nunca estuvo vacío --
    // el PLC revierte el valor en 1-2s, problema YA CONOCIDO y comunicado
    // al equipo de UTD: pisa 699-704 con su reloj real cada ciclo de
    // escaneo -- no hay más que ajustar de este lado hasta que ahí saquen
    // esa condición).
    public async Task<IReadOnlyList<string>> GuardarFechaHoraAsync(
        Dispositivo dispositivo, IReadOnlyList<(RegistroModbus Registro, double Valor)> cambios, CancellationToken ct = default)
    {
        using var _ = await _connectionFactory.BloquearAsync(dispositivo.Id, ct);
        return await EjecutarConMasterAsync(dispositivo, async master =>
        {
            try
            {
                foreach (var (registro, valor) in cambios)
                {
                    await EscribirEnMasterAsync(master, dispositivo, registro, valor);
                }

                await SiteConfigModbusIO.SalirModoEdicionFechaHoraAsync(master, dispositivo, _logger);

                // Misma espera/relectura que el flujo viejo por campo --
                // ver comentario grande de EsperaConfirmacion más arriba.
                await Task.Delay(EsperaConfirmacion);

                var noSostenidos = new List<string>();
                foreach (var (registro, valor) in cambios)
                {
                    try
                    {
                        var releido = await master.ReadHoldingRegistersAsync(dispositivo.SlaveId, (ushort)registro.Direccion, 1);
                        if (releido[0] != (ushort)valor)
                        {
                            _logger.LogWarning(
                                "'{Campo}' (dirección {Direccion}) de {Dispositivo}: no se sostuvo -- se escribió {Escrito}, {Espera}ms después vale {Actual}.",
                                registro.Nombre, registro.Direccion, dispositivo.Nombre, valor, EsperaConfirmacion.TotalMilliseconds, releido[0]);
                            noSostenidos.Add(registro.Nombre);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "No se pudo releer '{Campo}' (dirección {Direccion}) de {Dispositivo} para confirmar la escritura.",
                            registro.Nombre, registro.Direccion, dispositivo.Nombre);
                        noSostenidos.Add(registro.Nombre);
                    }
                }

                return (IReadOnlyList<string>)noSostenidos;
            }
            finally
            {
                await SiteConfigModbusIO.DevolverControlEscrituraAsync(master, dispositivo, _logger);
            }
        }, ct);
    }

    // Toma el registro de control (26) antes de escribir y lo devuelve
    // después -- igual que SiteConfigModbusIO.EscribirCamposAsync para Datos
    // del sitio/SMS/FTP (confirmado con hardware real que sin ese candado la
    // UTD revierte la escritura poco después, ver CONTEXTONuevo.md sección
    // 4). El control genérico de registros (RegistroControl.jsx, ej. el
    // switch de Bomba) pasa por acá. Fecha/Hora YA NO pasa por acá -- ver
    // EntrarModoEdicionFechaHoraAsync/GuardarFechaHoraAsync arriba (flujo
    // de dos pasos, EXPERIMENTAL).
    private async Task<bool> EscribirConControlAsync(IModbusMaster master, Dispositivo dispositivo, RegistroModbus registro, double valor)
    {
        if (!await SiteConfigModbusIO.TomarControlEscrituraAsync(master, dispositivo, _logger))
        {
            throw new InvalidOperationException(
                $"No se pudo tomar el control de escritura del dispositivo '{dispositivo.Nombre}'.");
        }

        try
        {
            await EscribirEnMasterAsync(master, dispositivo, registro, valor);
            return true;
        }
        finally
        {
            await SiteConfigModbusIO.DevolverControlEscrituraAsync(master, dispositivo, _logger);
        }
    }

    private static async Task EscribirEnMasterAsync(IModbusMaster master, Dispositivo dispositivo, RegistroModbus registro, double valor)
    {
        switch (registro.Tabla)
        {
            case TipoTablaModbus.Coil:
                await master.WriteSingleCoilAsync(dispositivo.SlaveId, (ushort)registro.Direccion, valor != 0);
                break;
            case TipoTablaModbus.HoldingRegister:
                await master.WriteSingleRegisterAsync(dispositivo.SlaveId, (ushort)registro.Direccion, (ushort)valor);
                break;
            default:
                throw new InvalidOperationException($"La tabla {registro.Tabla} es de solo lectura.");
        }
    }

    // RTU reutiliza la conexión persistente (ver IModbusConnectionFactory);
    // TCP abre una descartable por llamada. Compartido entre las tres
    // operaciones de arriba para no duplicar el manejo RTU/TCP tres veces.
    private async Task<T> EjecutarConMasterAsync<T>(Dispositivo dispositivo, Func<IModbusMaster, Task<T>> accion, CancellationToken ct)
    {
        if (dispositivo.Conexion == TipoConexion.Rtu)
        {
            var master = _connectionFactory.ObtenerMasterRtu(dispositivo);
            try
            {
                return await accion(master);
            }
            catch
            {
                _connectionFactory.CerrarConexionRtu(dispositivo.PuertoSerial!);
                throw;
            }
        }

        using var tcpClient = new TcpClient();
        await tcpClient.ConnectAsync(dispositivo.IpAddress!, dispositivo.Puerto, ct);
        using IModbusMaster masterTcp = _modbusFactory.CreateMaster(tcpClient);
        return await accion(masterTcp);
    }
}
