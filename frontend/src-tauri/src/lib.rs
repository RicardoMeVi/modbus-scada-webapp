use std::io::{Read, Write};
use std::net::{SocketAddr, TcpListener, TcpStream};
use std::process::Command;
use std::sync::Mutex;
use std::time::{Duration, Instant};

use tauri::{Manager, WebviewUrl, WebviewWindowBuilder};
use tauri_plugin_shell::process::{CommandChild, CommandEvent};
use tauri_plugin_shell::ShellExt;

// Puerto de siempre. Si otro programa de la laptop lo tiene ocupado, se
// usa uno libre que da Windows (ver elegir_puerto) -- el frontend usa
// direcciones relativas, así que funciona igual en cualquier puerto.
const PUERTO_PREFERIDO: u16 = 5136;
// Mismo binario para todas las versiones instaladas (el nombre no depende
// de productName) -- ver comentario grande más abajo sobre por qué se mata
// por este nombre antes de levantar el propio.
const SIDECAR_EXE: &str = "modbus-scada-api.exe";
// Lo que responde GET /api/salud del backend (ver Program.cs): así se
// distingue a nuestro backend de cualquier otro programa en el puerto.
const MARCA_SALUD: &str = "interrogador-portatil";

fn direccion(puerto: u16) -> SocketAddr {
    SocketAddr::from(([127, 0, 0, 1], puerto))
}

fn puerto_ocupado(puerto: u16) -> bool {
    TcpStream::connect_timeout(&direccion(puerto), Duration::from_millis(300)).is_ok()
}

// ¿Lo que responde en este puerto es nuestro backend? Antes bastaba con que
// "algo" aceptara la conexión: si otro programa tenía el 5136, la ventana se
// abría mostrando ESE programa en vez del Interrogador.
fn es_nuestro_backend(puerto: u16) -> bool {
    let Ok(mut conexion) = TcpStream::connect_timeout(&direccion(puerto), Duration::from_millis(300)) else {
        return false;
    };
    let _ = conexion.set_read_timeout(Some(Duration::from_secs(1)));
    let _ = conexion.set_write_timeout(Some(Duration::from_secs(1)));

    let pedido = format!(
        "GET /api/salud HTTP/1.1\r\nHost: 127.0.0.1:{puerto}\r\nConnection: close\r\n\r\n"
    );
    if conexion.write_all(pedido.as_bytes()).is_err() {
        return false;
    }

    let mut respuesta = Vec::new();
    let _ = (&mut conexion).take(8192).read_to_end(&mut respuesta);
    String::from_utf8_lossy(&respuesta).contains(MARCA_SALUD)
}

// Un puerto libre que asigna Windows (bind al 0 y se suelta enseguida).
fn puerto_libre() -> Option<u16> {
    TcpListener::bind("127.0.0.1:0")
        .ok()
        .and_then(|l| l.local_addr().ok())
        .map(|a| a.port())
}

// Guarda el proceso hijo del backend para poder matarlo al cerrar la
// ventana -- Tauri no lo hace solo (gotcha conocido de sidecars).
struct SidecarProcess(Mutex<Option<CommandChild>>);

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        // Tiene que ir primero. Si la app ya está abierta y el técnico la
        // vuelve a abrir (doble clic otra vez en el acceso directo), esta
        // segunda copia termina aquí mismo, antes del setup de abajo, y
        // solo trae al frente la ventana que ya estaba abierta. Antes la
        // segunda copia encontraba el puerto ocupado, cerraba el backend de
        // la primera (taskkill por nombre) y la primera quedaba sin
        // backend, con la ventana abierta pero muerta.
        .plugin(tauri_plugin_single_instance::init(|app, _args, _cwd| {
            if let Some(ventana) = app.get_webview_window("main") {
                let _ = ventana.unminimize();
                let _ = ventana.show();
                let _ = ventana.set_focus();
            }
        }))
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

            // Si una versión anterior (o una ejecución previa de esta misma
            // que no cerró bien) quedó corriendo en el puerto, la ventana
            // terminaba sirviendo ESE backend ajeno en vez del propio --
            // visto en campo como un 404 crudo de WebView2 al toparse con
            // rutas que ese backend viejo no tiene. Se mata cualquier
            // proceso con este nombre antes de levantar el propio para no
            // heredar ese estado.
            if puerto_ocupado(PUERTO_PREFERIDO) {
                log::warn!(
                    "Puerto {} ya ocupado al arrancar -- matando {} existente",
                    PUERTO_PREFERIDO,
                    SIDECAR_EXE
                );
                let _ = Command::new("taskkill")
                    .args(["/IM", SIDECAR_EXE, "/F"])
                    .output();

                let limite = Instant::now() + Duration::from_secs(5);
                while Instant::now() < limite && puerto_ocupado(PUERTO_PREFERIDO) {
                    std::thread::sleep(Duration::from_millis(200));
                }
            }

            // Si sigue ocupado, es OTRO programa de la laptop (taskkill solo
            // cierra el nuestro): en vez de pelear por el puerto, se usa uno
            // libre. Antes el backend fallaba al arrancar y la ventana se
            // abría mostrando ese otro programa.
            let puerto = if puerto_ocupado(PUERTO_PREFERIDO) {
                match puerto_libre() {
                    Some(libre) => {
                        log::warn!(
                            "Puerto {} ocupado por otro programa -- se usa el {}",
                            PUERTO_PREFERIDO,
                            libre
                        );
                        libre
                    }
                    None => PUERTO_PREFERIDO,
                }
            } else {
                PUERTO_PREFERIDO
            };
            let url_backend = format!("http://127.0.0.1:{puerto}");

            // --urls por línea de comandos: gana sobre el "Urls" de
            // appsettings.Campo.json (que trae el 5136 fijo).
            let (mut rx, child) = app
                .shell()
                .sidecar("modbus-scada-api")
                .expect("no se encontró el sidecar del backend")
                .args(["--urls", url_backend.as_str()])
                .env("ASPNETCORE_ENVIRONMENT", "Campo")
                .env("ASPNETCORE_URLS", url_backend.as_str())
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
            // EnsureCreated()/Kestrel siguen arrancando. Se pregunta por
            // /api/salud y no basta con que el puerto acepte conexiones: así
            // nunca se abre la ventana sobre otro programa.
            let app_handle = app.handle().clone();
            std::thread::spawn(move || {
                let deadline = Instant::now() + Duration::from_secs(30);
                let mut listo = false;

                while Instant::now() < deadline {
                    if es_nuestro_backend(puerto) {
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
                    WebviewUrl::External(url_backend.parse().expect("URL inválida"))
                } else {
                    log::error!(
                        "El backend nunca respondió en {} -- se muestra la pantalla de error",
                        url_backend
                    );
                    WebviewUrl::App("error-arranque.html".into())
                };

                // La pantalla de error necesita saber en qué puerto quedó el
                // backend para reintentar (ya no es siempre el 5136).
                WebviewWindowBuilder::new(&app_handle, "main", url)
                    .title("Interrogador portátil")
                    .inner_size(1200.0, 800.0)
                    .initialization_script(&format!("window.__PUERTO_BACKEND__ = {puerto};"))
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
