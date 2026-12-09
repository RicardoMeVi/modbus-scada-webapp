# Capturador PASIVO de trafico Modbus RTU en el bus RS-485.
#
# Para que sirve: ver byte a byte lo que manda el Interrogador Kinco
# original a la UTD (por ejemplo al cambiar el Ano), y compararlo con lo
# que manda la app. Solo ESCUCHA: nunca transmite nada al bus.
#
# Conexion: el adaptador USB-RS485 de la notebook va en PARALELO al bus
# donde estan el Interrogador y la UTD (A con A, B con B). La app y
# ModScan tienen que estar CERRADOS (ocupan el puerto).
#
# Uso:  scripts\sniffer-rs485.bat            (pregunta el puerto)
#       powershell -ExecutionPolicy Bypass -File scripts\sniffer-rs485.ps1 -Puerto COM11
# Se detiene con Ctrl+C. El log queda en Documentos\captura-rs485-<fecha>.log

param(
    [string]$Puerto = "COM11",
    [int]$Baudios = 9600,
    [int]$SilencioMs = 8,   # pausa que separa una trama de la siguiente
    [string]$Salida = ""
)

$ErrorActionPreference = "Stop"
if (-not $Salida) { $Salida = Join-Path ([Environment]::GetFolderPath("MyDocuments")) ("captura-rs485-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".log") }

function Get-Crc([byte[]]$b, [int]$ini, [int]$len) {
    $crc = 0xFFFF
    for ($k = $ini; $k -lt $ini + $len; $k++) {
        $crc = $crc -bxor $b[$k]
        for ($i = 0; $i -lt 8; $i++) { if ($crc -band 1) { $crc = ($crc -shr 1) -bxor 0xA001 } else { $crc = $crc -shr 1 } }
    }
    return $crc
}

function Test-Crc([byte[]]$b, [int]$ini, [int]$len) {
    if ($len -lt 4) { return $false }
    $c = Get-Crc $b $ini ($len - 2)
    return ($b[$ini + $len - 2] -eq ($c -band 0xFF)) -and ($b[$ini + $len - 1] -eq ($c -shr 8))
}

function U16([byte[]]$b, [int]$i) { return ([int]$b[$i] -shl 8) -bor [int]$b[$i + 1] }

# Longitudes posibles de una trama segun la funcion (pedido o respuesta).
function Get-Largos([byte[]]$b, [int]$i, [int]$resto) {
    if ($resto -lt 4) { return @() }
    $fn = $b[$i + 1]
    $l = @()
    if ($fn -band 0x80) { return @(5) }
    switch ($fn) {
        { $_ -in 1, 2, 3, 4 } { $l += 8; if ($resto -ge 3) { $l += 5 + $b[$i + 2] } }
        { $_ -in 5, 6 } { $l += 8 }
        { $_ -in 15, 16 } { $l += 8; if ($resto -ge 7) { $l += 9 + $b[$i + 6] } }
        default { }
    }
    return $l
}

function Describe([byte[]]$b, [int]$i, [int]$len, [ref]$ultimoPedido) {
    $esc = $b[$i]; $fn = $b[$i + 1]
    if ($fn -band 0x80) { return "esclavo $esc EXCEPCION fn $($fn -band 0x7F) codigo $($b[$i+2])" }
    switch ($fn) {
        { $_ -in 1, 2, 3, 4 } {
            $tabla = @{1 = "coils"; 2 = "entradas"; 3 = "holding"; 4 = "input regs" }[$fn]
            if ($len -eq 8 -and ($len -ne 5 + $b[$i + 2])) {
                $d = U16 $b ($i + 2); $q = U16 $b ($i + 4)
                $ultimoPedido.Value = @{ fn = $fn; dir = $d; cant = $q }
                return "PEDIDO  leer $tabla dir $d cant $q"
            }
            $n = $b[$i + 2]
            if ($fn -in 3, 4) {
                $vals = @(); for ($k = 0; $k -lt $n / 2; $k++) { $vals += U16 $b ($i + 3 + 2 * $k) }
                $base = if ($ultimoPedido.Value -and $ultimoPedido.Value.fn -eq $fn) { $ultimoPedido.Value.dir } else { -1 }
                if ($base -ge 0) {
                    $txt = @(); for ($k = 0; $k -lt $vals.Count; $k++) { $txt += "{0}={1}" -f ($base + $k), $vals[$k] }
                    return "RESPUESTA ${tabla}: " + ($txt -join " ")
                }
                return "RESPUESTA ${tabla}: " + ($vals -join " ")
            }
            $bits = @(); for ($k = 0; $k -lt $n; $k++) { $bits += [Convert]::ToString($b[$i + 3 + $k], 2).PadLeft(8, '0') }
            return "RESPUESTA $tabla (bytes): " + ($bits -join " ")
        }
        5 { $d = U16 $b ($i + 2); $v = if ((U16 $b ($i + 4)) -eq 0xFF00) { "ON" } else { "OFF" }; return "ESCRIBIR coil $d = $v" }
        6 { return "ESCRIBIR holding {0} = {1}" -f (U16 $b ($i + 2)), (U16 $b ($i + 4)) }
        15 { return "ESCRIBIR varias coils desde {0} cant {1}" -f (U16 $b ($i + 2)), (U16 $b ($i + 4)) }
        16 {
            $d = U16 $b ($i + 2); $q = U16 $b ($i + 4)
            if ($len -eq 8) { return "OK escritura multiple desde $d cant $q" }
            $txt = @(); for ($k = 0; $k -lt $q; $k++) { $txt += "{0}={1}" -f ($d + $k), (U16 $b ($i + 7 + 2 * $k)) }
            return "ESCRIBIR holding (fn16) " + ($txt -join " ")
        }
        default { return "funcion $fn" }
    }
}

function Write-Log([string]$linea) { $linea | Tee-Object -FilePath $Salida -Append }

$sp = New-Object System.IO.Ports.SerialPort $Puerto, $Baudios, ([System.IO.Ports.Parity]::None), 8, ([System.IO.Ports.StopBits]::One)
$sp.ReadTimeout = 50
try { $sp.Open() } catch { Write-Host "No se pudo abrir $Puerto. Cierra la app y ModScan. ($($_.Exception.Message))" -ForegroundColor Red; exit 1 }

Write-Log ("# Captura pasiva {0} {1} baudios, inicio {2}" -f $Puerto, $Baudios, (Get-Date -Format "yyyy-MM-dd HH:mm:ss.fff"))
Write-Host "Escuchando... (Ctrl+C para terminar). Log: $Salida" -ForegroundColor Cyan

$buf = New-Object System.Collections.Generic.List[byte]
$ultimoByte = [Diagnostics.Stopwatch]::StartNew()
$inicioTrama = Get-Date
$ultimoPedido = $null
$tmp = New-Object byte[] 512

try {
    while ($true) {
        if ($sp.BytesToRead -gt 0) {
            if ($buf.Count -eq 0) { $inicioTrama = Get-Date }
            $n = $sp.Read($tmp, 0, $tmp.Length)
            for ($k = 0; $k -lt $n; $k++) { $buf.Add($tmp[$k]) }
            $ultimoByte.Restart()
            continue
        }
        if ($buf.Count -gt 0 -and $ultimoByte.ElapsedMilliseconds -ge $SilencioMs) {
            $b = $buf.ToArray(); $buf.Clear()
            $hora = $inicioTrama.ToString("HH:mm:ss.fff")
            # Separar tramas pegadas usando el CRC
            $i = 0
            while ($i -lt $b.Length) {
                $resto = $b.Length - $i
                $hecho = $false
                foreach ($len in (Get-Largos $b $i $resto)) {
                    if ($len -le $resto -and (Test-Crc $b $i $len)) {
                        $hex = ($b[$i..($i + $len - 1)] | ForEach-Object { $_.ToString("X2") }) -join " "
                        Write-Log ("{0}  {1,-60}  {2}" -f $hora, (Describe $b $i $len ([ref]$ultimoPedido)), $hex)
                        $i += $len; $hecho = $true; break
                    }
                }
                if (-not $hecho) {
                    $hex = ($b[$i..($b.Length - 1)] | ForEach-Object { $_.ToString("X2") }) -join " "
                    Write-Log ("{0}  {1,-60}  {2}" -f $hora, "(bytes sin trama valida)", $hex)
                    break
                }
            }
        } else {
            Start-Sleep -Milliseconds 1
        }
    }
}
finally {
    $sp.Close()
    Write-Log ("# Fin {0}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss.fff"))
}
