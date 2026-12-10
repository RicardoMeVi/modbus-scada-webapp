# Bateria de pruebas para cambiar (y sostener) el Ano del reloj de la UTD
# por Modbus, probando distintas formas de escribirlo.
#
# Como sabe si funciono: lee el registro 4 (copia del reloj real que la
# UTD refresca cada ~100 ms; es lo que muestra su pantalla principal).
# La 701 NO sirve para verificar: conserva lo que se le escribe aunque el
# reloj no lo tome.
#
# Si una variante funciona: la marca como EXITO, regresa el ano al valor
# original con esa misma variante y se detiene. Al final siempre deja
# Escoger=1, coils 10/11 apagados, 716=1, el candado 26 como estaba y la
# 701 igual al reloj.
#
# Uso:  scripts\pruebas-anio.bat
#       powershell -ExecutionPolicy Bypass -File scripts\pruebas-anio.ps1 -Puerto COM11 -AnioObjetivo 2025
#       -Variantes B,D   (correr solo algunas)
# Log en Documentos\pruebas-anio-<fecha>.log. Cerrar antes la app y ModScan.

param(
    [string]$Puerto = "COM11",
    [int]$Esclavo = 1,
    [int]$AnioObjetivo = 2025,
    [string[]]$Variantes = @("A", "B", "C", "D", "E", "F", "G"),
    [string]$Salida = ""
)

$ErrorActionPreference = "Stop"
if (-not $Salida) { $Salida = Join-Path ([Environment]::GetFolderPath("MyDocuments")) ("pruebas-anio-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".log") }

function Write-Log([string]$t) { ("{0}  {1}" -f (Get-Date -Format "HH:mm:ss.fff"), $t) | Tee-Object -FilePath $Salida -Append }

function Get-Crc([byte[]]$b) {
    $crc = 0xFFFF
    foreach ($x in $b) { $crc = $crc -bxor $x; for ($i = 0; $i -lt 8; $i++) { if ($crc -band 1) { $crc = ($crc -shr 1) -bxor 0xA001 } else { $crc = $crc -shr 1 } } }
    return $crc
}
function Send-Frame([byte[]]$pdu, [int]$esperado) {
    $c = Get-Crc $pdu; $req = $pdu + [byte[]]@(($c -band 0xFF), ($c -shr 8))
    for ($intento = 1; $intento -le 3; $intento++) {
        $script:sp.DiscardInBuffer(); $script:sp.Write($req, 0, $req.Length)
        $buf = New-Object byte[] 300; $n = 0; $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($n -lt $esperado -and $sw.ElapsedMilliseconds -lt 1500) {
            if ($script:sp.BytesToRead -gt 0) { $n += $script:sp.Read($buf, $n, $buf.Length - $n) } else { Start-Sleep -Milliseconds 3 }
            if ($n -ge 5 -and ($buf[1] -band 0x80)) { throw "Excepcion Modbus $($buf[2]) en fn $($pdu[1])" }
        }
        if ($n -ge $esperado) { return , $buf[0..($n - 1)] }
        Start-Sleep -Milliseconds 100
    }
    throw "Sin respuesta (fn $($pdu[1]))"
}
function Read-Regs([int]$ini, [int]$cant) {
    $r = Send-Frame ([byte[]]@($Esclavo, 3, ($ini -shr 8), ($ini -band 0xFF), 0, $cant)) (5 + 2 * $cant)
    $v = @(); for ($i = 0; $i -lt $cant; $i++) { $v += (([int]$r[3 + 2 * $i] -shl 8) -bor [int]$r[4 + 2 * $i]) }; return , $v
}
function W06([int]$d, [int]$v) { $null = Send-Frame ([byte[]]@($Esclavo, 6, ($d -shr 8), ($d -band 0xFF), ($v -shr 8), ($v -band 0xFF))) 8 }
function W16([int]$ini, [int[]]$vals) {
    $pdu = [byte[]]@($Esclavo, 16, ($ini -shr 8), ($ini -band 0xFF), 0, $vals.Count, (2 * $vals.Count))
    foreach ($v in $vals) { $pdu += [byte[]]@(($v -shr 8), ($v -band 0xFF)) }
    $null = Send-Frame $pdu 8
}
function WCoil([int]$d, [bool]$on) { $hi = if ($on) { 0xFF } else { 0 }; $null = Send-Frame ([byte[]]@($Esclavo, 5, ($d -shr 8), ($d -band 0xFF), $hi, 0)) 8 }
function Anio-Reloj { return (Read-Regs 4 1)[0] }
function Reloj-Txt { $r = Read-Regs 2 6; return "{0:D2}/{1:D2}/{2} {3:D2}:{4:D2}:{5:D2}" -f $r[0], $r[1], $r[2], $r[3], $r[4], $r[5] }

# Espera N ms; si se pasa $RefrescarEscoger, reescribe Escoger=0 cada 500 ms
# (como hace la macro modhrfecha del Interrogador mientras "Modificar" esta
# encendido). Va registrando el ano del reloj cada segundo.
function Esperar([int]$ms, [switch]$RefrescarEscoger, [int]$RepetirAnio = -1) {
    $sw = [Diagnostics.Stopwatch]::StartNew(); $proxLog = 0; $proxEsc = 0; $proxAnio = 0
    while ($sw.ElapsedMilliseconds -lt $ms) {
        if ($RefrescarEscoger -and $sw.ElapsedMilliseconds -ge $proxEsc) { W06 715 0; $proxEsc += 500 }
        if ($RepetirAnio -ge 0 -and $sw.ElapsedMilliseconds -ge $proxAnio) { W06 701 $RepetirAnio; $proxAnio += 300 }
        if ($sw.ElapsedMilliseconds -ge $proxLog) { Write-Log ("     t={0,5}ms reloj {1} | 701={2} 715={3}" -f $sw.ElapsedMilliseconds, (Reloj-Txt), (Read-Regs 701 1)[0], (Read-Regs 715 1)[0]); $proxLog += 1000 }
        Start-Sleep -Milliseconds 50
    }
}

function Dejar-Normal {
    try { WCoil 10 $false } catch { }
    try { WCoil 11 $false } catch { }
    try { W06 716 1 } catch { }
    try { W06 715 1 } catch { }
}

# ---------------- Variantes ----------------
$descripciones = @{
    A = "Como la app hoy: coil 11 + 716=0 + 715=0, bloque 699-706 en fn16, espera 2 s, salir"
    B = "Como el Interrogador: coil 10 + Escoger=0 refrescado cada 500 ms, ano con fn16 (1 registro), sostener 10 s"
    C = "Escoger=0 primero, esperar 5 s, recien ahi escribir el ano (fn06), sostener 5 s"
    D = "Escoger=0 y escribir el ano cada 300 ms durante 10 s"
    E = "Escribir el ano primero (con Escoger=1) y despues Escoger=0 por 5 s"
    F = "Todo junto: coils 10 y 11 + 716=0 + 715=0, bloque fn16, sostener 10 s refrescando Escoger"
    G = "Solo 716=0 (sin tocar 715), escribir el ano, sostener 5 s"
}

function Ejecutar([string]$v, [int]$anio) {
    $r = Read-Regs 2 6   # dia, mes, anio, hora, min, seg del reloj real
    $bloque = @($r[0], $r[1], $anio, $r[3], 0, $r[4], 0, $r[5])   # 699..706 (703 y 705 son huecos)
    switch ($v) {
        "A" { WCoil 11 $true; W06 716 0; W06 715 0; W16 699 $bloque; Esperar 2000; WCoil 11 $false; W06 716 1; W06 715 1 }
        "B" { WCoil 10 $true; Esperar 1500 -RefrescarEscoger; W16 701 @($anio); Esperar 10000 -RefrescarEscoger; WCoil 10 $false; W06 715 1 }
        "C" { W06 715 0; Esperar 5000; W06 701 $anio; Esperar 5000; W06 715 1 }
        "D" { W06 715 0; Esperar 10000 -RepetirAnio $anio; W06 715 1 }
        "E" { W06 701 $anio; W06 715 0; Esperar 5000; W06 715 1 }
        "F" { WCoil 10 $true; WCoil 11 $true; W06 716 0; W06 715 0; W16 699 $bloque; Esperar 10000 -RefrescarEscoger; WCoil 10 $false; WCoil 11 $false; W06 716 1; W06 715 1 }
        "G" { W06 716 0; W06 701 $anio; Esperar 5000; W06 716 1 }
    }
}

$script:sp = New-Object System.IO.Ports.SerialPort $Puerto, 9600, ([System.IO.Ports.Parity]::None), 8, ([System.IO.Ports.StopBits]::One)
try { $script:sp.Open() } catch { Write-Host "No se pudo abrir $Puerto. Cierra la app y ModScan. ($($_.Exception.Message))" -ForegroundColor Red; exit 1 }

$r26 = $null
$exito = $null
try {
    $r26 = (Read-Regs 26 1)[0]
    $anioOriginal = Anio-Reloj
    Write-Log "Inicio. Reloj UTD: $(Reloj-Txt) | ano original=$anioOriginal | objetivo=$AnioObjetivo | candado26=$r26"
    if ($anioOriginal -eq $AnioObjetivo) { throw "El reloj ya esta en $AnioObjetivo; usa otro -AnioObjetivo" }
    W06 26 1

    foreach ($v in $Variantes) {
        $v = $v.ToUpper()
        if (-not $descripciones.ContainsKey($v)) { Write-Log "Variante desconocida: $v"; continue }
        Write-Log "=== Variante ${v}: $($descripciones[$v])"
        try { Ejecutar $v $AnioObjetivo } catch { Write-Log "   ERROR: $($_.Exception.Message)" }
        Dejar-Normal
        Esperar 4000
        $anioAhora = Anio-Reloj
        if ($anioAhora -eq $AnioObjetivo) {
            Write-Log "   >>> EXITO: el reloj real tomo el ano $AnioObjetivo con la variante $v"
            $exito = $v
            break
        }
        Write-Log "   No funciono: el reloj sigue en $anioAhora"
        W06 701 $anioAhora   # que la 701 no quede con un ano que la UTD no tiene
    }

    if ($exito) {
        Write-Log "=== Regresando el ano a $anioOriginal con la variante $exito (y comprobando que se sostiene)"
        try { Ejecutar $exito $anioOriginal } catch { Write-Log "   ERROR: $($_.Exception.Message)" }
        Dejar-Normal
        Esperar 6000
        Write-Log "   Ano del reloj tras regresar: $(Anio-Reloj) (esperado $anioOriginal)"
    } else {
        Write-Log "Ninguna variante cambio el ano."
    }
}
finally {
    try {
        Dejar-Normal
        $a = Anio-Reloj
        W06 701 $a
        if ($null -ne $r26) { W06 26 $r26 }
        Write-Log "Fin. Reloj UTD: $(Reloj-Txt) | 701=$((Read-Regs 701 1)[0]) 715=$((Read-Regs 715 1)[0]) 716=$((Read-Regs 716 1)[0]) 26=$((Read-Regs 26 1)[0])"
    } catch { Write-Log "Error al dejar el equipo normal: $($_.Exception.Message)" }
    $script:sp.Close()
    Write-Host "`nLog: $Salida" -ForegroundColor Cyan
}
