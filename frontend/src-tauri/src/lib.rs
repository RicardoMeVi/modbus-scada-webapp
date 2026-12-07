use std::net::{SocketAddr, TcpStream};
use std::process::Command;
use std::sync::Mutex;
use std::time::{Duration, Instant};

use tauri::{Manager, WebviewUrl, WebviewWindowBuilder};
use tauri_plugin_shell::process::{CommandChild, CommandEvent};
use tauri_plugin_shell::ShellExt;

const SIDECAR_URL: &str = "http://127.0.0.1:5136";
const SIDECAR_ADDR: &str = "127.0.0.1:5136";
// Mismo binario para todas las versiones instaladas (el nombre no depende
// de productName) -- ver comentario grande más abajo sobre por qué se mata
// por este nombre antes de levantar el propio.
const SIDECAR_EXE: &str = "modbus-scada-api.exe";

// Guarda el proceso hijo del backend para poder matarlo al cerrar la
// ventana -- Tauri no lo hace solo (gotcha conocido de sidecars).
struct SidecarProcess(Mutex<Option<CommandChild>>);

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_shell::init())
        .manage(SidecarProcess(Mutex::new(None)))
        .setup(|app| {
            // Antes esto solo se activaba en debug (`cfg!(debug_assertions)`)
            // -- pero `tauri build`/`tauri:build` (lo que genera el .exe de
            // campo) siempre es release, así que el plugin nunca se
            // registraba ahí y la app instalada nunca escribió ningún
            // archivo de log, ni para esto ni para nada. Se activa siempre
            // para poder diagnosticar en campo (ver %LOCALAPPDATA%\<identifier>\logs\).
            app.handle().plugin(
                tauri_plugin_log::Builder::default()
                    .level(log::LevelFilter::Info)
                    .build(),
            )?;

            // El puerto 5136 está fijo (ver SIDECAR_URL) y es el mismo para
            // cualquier versión instalada -- productName cambió ("Interrogador
            // portátil" vs. el nombre anterior) pero eso solo afecta el acceso
            // directo/carpeta de instalación, no el puerto. Si una versión
            // anterior (o una ejecución previa de esta misma que no cerró
            // bien) quedó corriendo, el check de "¿ya responde algo acá?" de
            // abajo lo encuentra listo de entrada y la ventana terminaba
            // sirviendo ESE backend ajeno en vez del propio -- visto en campo
            // como un 404 crudo de WebView2 al toparse con rutas que ese
            // backend viejo no tiene. Se mata cualquier proceso con este
            // nombre antes de levantar el propio para no heredar ese estado.
            if TcpStream::connect_timeout(
                &SIDECAR_ADDR.parse().expect("dirección inválida"),
                Duration::from_millis(300),
            )
            .is_ok()
            {
                log::warn!(
                    "Puerto {} ya ocupado al arrancar -- matando {} existente",
                    SIDECAR_ADDR,
                    SIDECAR_EXE
                );
                let _ = Command::new("taskkill")
                    .args(["/IM", SIDECAR_EXE, "/F"])
                    .output();

                let limite = Instant::now() + Duration::from_secs(5);
                while Instant::now() < limite {
                    if TcpStream::connect_timeout(
                        &SIDECAR_ADDR.parse().expect("dirección inválida"),
                        Duration::from_millis(200),
                    )
                    .is_err()
                    {
                        break;
                    }
                    std::thread::sleep(Duration::from_millis(200));
                }
            }

            let (mut rx, child) = app
                .shell()
                .sidecar("modbus-scada-api")
                .expect("no se encontró el sidecar del backend")
                .env("ASPNETCORE_ENVIRONMENT", "Campo")
                .env("ASPNETCORE_URLS", SIDECAR_URL)
                .spawn()
                .expect("no se pudo iniciar el backend");

            app.state::<SidecarProcess>()
                .0
                .lock()
                .unwrap()
                .replace(child);

            // Registra la salida del backend en el log de Tauri -- ayuda a
            // diagnosticar si el sidecar falla al arrancar.
            tauri::async_runtime::spawn(async move {
                while let Some(event) = rx.recv().await {
                    match event {
                        CommandEvent::Stderr(line) => {
                            log::warn!("[backend] {}", String::from_utf8_lossy(&line));
                        }
                        CommandEvent::Stdout(line) => {
                            log::info!("[backend] {}", String::from_utf8_lossy(&line));
                        }
                        _ => {}
                    }
                }
            });

            // No se crea la ventana hasta que el backend responda -- evita
            // mostrar una pantalla de "conexión rechazada" mientras
            // EnsureCreated()/Kestrel siguen arrancando. En este backend
            // ambos terminan antes de que el puerto acepte conexiones, así
            // que un simple connect es suficiente como señal de "listo".
            let app_handle = app.handle().clone();
            std::thread::spawn(move || {
                let addr: SocketAddr = SIDECAR_ADDR.parse().expect("dirección inválida");
                let deadline = Instant::now() + Duration::from_secs(30);
                let mut listo = false;

                while Instant::now() < deadline {
                    if TcpStream::connect_timeout(&addr, Duration::from_millis(300)).is_ok() {
                        listo = true;
                        break;
                    }
                    std::thread::sleep(Duration::from_millis(200));
                }

                // Si el backend nunca respondió, abrir la ventana apuntando
                // igual a esa URL solo muestra el error crudo de WebView2 en
                // inglés (visto en campo: "No se encuentra esta página de
                // 127.0.0.1") -- en su lugar se muestra una pantalla propia,
                // simple y en español (ver public/error-arranque.html), que
                // reintenta sola en cuanto el backend responde.
                let url = if listo {
                    WebviewUrl::External(SIDECAR_URL.parse().expect("URL inválida"))
                } else {
                    log::error!(
                        "El backend nunca respondió en {} -- se muestra la pantalla de error",
                        SIDECAR_URL
                    );
                    WebviewUrl::App("error-arranque.html".into())
                };

                WebviewWindowBuilder::new(&app_handle, "main", url)
                    .title("Interrogador portátil")
                    .inner_size(1200.0, 800.0)
                    .build()
                    .expect("no se pudo crear la ventana principal");
            });

            Ok(())
        })
        .on_window_event(|window, event| {
            if let tauri::WindowEvent::CloseRequested { .. } = event {
                if let Some(child) = window
                    .app_handle()
                    .state::<SidecarProcess>()
                    .0
                    .lock()
                    .unwrap()
                    .take()
                {
                    let _ = child.kill();
                }
            }
        })
        .run(tauri::generate_context!())
        .expect("error while running tauri application");
}
