# Prepara una notebook nueva con todo lo necesario para compilar este
# proyecto (backend .NET, frontend React/Vite, instalador Tauri) --
# pensado para correrse UNA sola vez en un equipo recién formateado, antes
# de clonar el repo. VSCode y GitHub Desktop no se instalan acá (el usuario
# ya los tiene) -- esto cubre el resto: .NET SDK, Node.js, y el toolchain
# de Rust + C++ que Tauri necesita para compilar la ventana nativa del
# ejecutable de campo.
#
# Uso: abrir PowerShell como Administrador, pararse en la raíz del repo (o
# donde sea) y correr:
#   powershell -ExecutionPolicy Bypass -File scripts/preparar-notebook.ps1
#
# Requiere Windows 10/11 con winget ya instalado (viene de fábrica en
# versiones recientes de Windows -- si falta, hay que instalar "App
# Installer" desde la Microsoft Store primero).

$ErrorActionPreference = "Stop"

function Instalar-Si-Falta {
    param(
        [string]$Id,
        [string]$Descripcion,
        [string]$Override = $null
    )

    Write-Host "`n== $Descripcion ==" -ForegroundColor Cyan

    $yaInstalado = winget list --id $Id --accept-source-agreements 2>$null | Select-String $Id
    if ($yaInstalado) {
        Write-Host "Ya está instalado, se omite." -ForegroundColor DarkGray
        return
    }

    $args = @("install", "--id", $Id, "--accept-package-agreements", "--accept-source-agreements", "--silent")
    if ($Override) {
        $args += @("--override", $Override)
    }

    winget @args
}

# .NET 8 SDK -- para compilar/publicar el backend (ModbusScada.Api).
Instalar-Si-Falta -Id "Microsoft.DotNet.SDK.8" -Descripcion ".NET 8 SDK"

# Node.js LTS -- para el frontend (React/Vite) y para correr los scripts
# de build (npm run build:campo, npm run tauri:build).
Instalar-Si-Falta -Id "OpenJS.NodeJS.LTS" -Descripcion "Node.js (LTS)"

# Rust -- Tauri compila su parte nativa (el "shell" de la ventana) en Rust.
# rustup instala el toolchain por su cuenta la primera vez que se usa
# cargo/rustc; con el target MSVC (el que usa Windows) ya seleccionado por
# defecto en instalaciones nuevas de rustup en Windows.
Instalar-Si-Falta -Id "Rustlang.Rustup" -Descripcion "Rust (rustup)"

# Build Tools de Visual Studio con el workload de C++ -- Tauri (y el
# target de Rust para Windows) lo necesitan para compilar; sin esto,
# "npm run tauri:build" falla pidiendo "link.exe no encontrado" o similar.
# El --override le dice al instalador qué workload instalar sin abrir la
# UI del Visual Studio Installer.
Instalar-Si-Falta -Id "Microsoft.VisualStudio.2022.BuildTools" `
    -Descripcion "Visual Studio Build Tools (C++)" `
    -Override "--quiet --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"

Write-Host "`n== Listo ==" -ForegroundColor Green
Write-Host "Cerrá esta terminal y abrí una nueva (o reiniciá la notebook) antes de clonar" -ForegroundColor Yellow
Write-Host "el repo y compilar -- recién instalado, el PATH todavía no se actualizó en" -ForegroundColor Yellow
Write-Host "esta sesión de PowerShell." -ForegroundColor Yellow

Write-Host "`nPara confirmar que todo quedó bien, en una terminal NUEVA correr:"
Write-Host "  dotnet --version"
Write-Host "  node --version"
Write-Host "  npm --version"
Write-Host "  rustc --version"
Write-Host "  cargo --version"
