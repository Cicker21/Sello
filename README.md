<div align="center">

<img src="C%23/Assets/Square44x44Logo.targetsize-256.png" alt="Logo de Sello" width="110" height="110">

<h3 align="center">Cicker Sello</h3>

<p align="center">

Gestor de contraseñas local, cifrado con AES-256-GCM

<br>

Sincronización entre tus dispositivos dentro de tu propia red, sin nube

<br>

<a href="https://github.com/Cicker21/Sello/releases"><strong>Descargar la versión más reciente »</strong></a>

<br>

<span><a href="https://github.com/Cicker21/Sello/issues/new?assignees=Cicker21\&labels=bug\&projects=\&template=bug\_report.md">Report Bug</a>
<span> | </span>
<a padding="30" href="https://github.com/Cicker21/Sello/issues/new?assignees=Cicker21\&labels=enhancement\&projects=\&template=feature\_request.md">Request Feature</a>
<span> | </span>
<a href="https://github.com/Cicker21/Sello/issues/new?assignees=Cicker21\&labels=help+wanted%252C+question\&projects=\&template=question.md">Make a Question</a>
</span>

</p>

</div>

![Issues](https://img.shields.io/github/issues/Cicker21/Sello) ![License](https://img.shields.io/github/license/Cicker21/Sello)



## Languages 🇬🇧

If you want a translation of the app into English or another language, please create a request in the issues section.



## Descripción

Sello es una aplicación de escritorio para Windows, programada en C# con WinUI 3, para guardar contraseñas y cualquier otro dato de forma cómoda y segura.

- **Tú decides la estructura.** Cada bóveda es una tabla con las columnas que quieras (texto, URL, fecha, número…). Cada columna puede ser cifrada, oculta, obligatoria o única.
- **Todo se queda en tu equipo.** Los datos se guardan en una base de datos SQLite local; no hay servidores ni cuentas.
- **Sincronización en red local.** Mantén varios equipos al día sin pasar por internet ni por servicios de terceros.
- **Generador de contraseñas** criptográficamente seguro, con mayúsculas, minúsculas (incluidas ñ y ç), números y símbolos.
- **Importación desde CSV**, para empezar con los datos que ya tienes.



## Seguridad

- **Cifrado AES-256-GCM.** Cada valor cifrado lleva su propio nonce aleatorio y una etiqueta de autenticación, así que cualquier alteración de los datos se detecta al descifrar.
- **Clave derivada de la contraseña maestra** con PBKDF2-SHA256 (600.000 iteraciones) y una sal aleatoria por bóveda. La clave solo existe en memoria mientras la bóveda está abierta y se borra al bloquearla.
- **La contraseña maestra no se guarda en ningún sitio.** Si la olvidas, los datos cifrados no se pueden recuperar.
- **Bloqueo automático** tras un tiempo sin usar la app (configurable en Ajustes).
- **Portapapeles protegido.** Los datos sensibles copiados no quedan en el historial del portapapeles de Windows y se borran pasados unos segundos.



## Sincronización en red local

Sello sustituye la antigua copia en Google Drive por una sincronización directa entre dispositivos de la misma red:

- Solo sincronizan los equipos que tienen **la misma contraseña maestra y la misma estructura de columnas**.
- El puerto (TCP **53110** por defecto) solo se abre en **redes de confianza**, identificadas por el nombre de la Wi-Fi (SSID) o por la MAC del router.
- Solo se habla con **dispositivos de confianza** (por SSID, MAC y/o IP).
- Los dos equipos se autentican mutuamente sin enviar la contraseña, y toda la comunicación va cifrada con AES-GCM con claves nuevas en cada sesión.
- Las entradas nuevas se copian, las borradas se borran y, si una entrada cambió en los dos equipos, gana la modificación más reciente. En Ajustes eliges qué cambios acepta cada equipo.

> En Windows 11 24H2 y posteriores, leer el SSID de la Wi-Fi requiere el permiso de ubicación. Si no lo concedes, la red se puede identificar por la MAC del router.



## Primeros pasos

1. Descarga la última versión desde <a href="https://github.com/Cicker21/Sello/releases">Releases</a>.
2. Al abrir Sello por primera vez, crea una bóveda nueva: elige tu contraseña maestra y define las columnas desde cero o importando un CSV.
3. Pulsa «Ayuda» (abajo a la izquierda de la ventana principal) para ver la guía completa.

La mayoría de las acciones se hacen con doble clic sobre la tabla:

| Acción | Resultado |
| --- | --- |
| Doble clic izquierdo en una celda | Copia su contenido |
| Doble clic derecho en una celda | La edita ahí mismo (Enter guarda, Esc cancela) |
| Doble clic izquierdo en el título de una columna oculta | Muestra u oculta sus datos |
| Doble clic derecho en el título de una columna | Ordena ascendente / descendente |

Al añadir una entrada, la contraseña se rellena sola con la última generada y la URL con la del navegador abierto.

Si tienes alguna duda, abre una pregunta (Question) en la sección <a href="https://github.com/Cicker21/Sello/issues">Issues</a>.



## Requisitos

- Windows 10 (versión 1809) o posterior, en x64, x86 o ARM64.
- Los datos se guardan en un único archivo, `sello.db`, dentro de la carpeta de datos locales de la aplicación (`%LOCALAPPDATA%\Sello`; si la instalas como paquete, Windows lo ubica dentro de `%LOCALAPPDATA%\Packages`). Haz copia de ese archivo si quieres un respaldo manual.



## Estructura del repositorio

| Carpeta | Contenido |
| --- | --- |
| `C#/` | Aplicación de escritorio para Windows (WinUI 3, .NET 8) |
| `Android/` | Aplicación para Android (.NET MAUI), en desarrollo |

Para compilar la versión de escritorio necesitas Visual Studio 2022 o posterior con la carga de trabajo de desarrollo de aplicaciones de Windows (Windows App SDK). Abre `C#/Sello.slnx`.



## Contact 🇬🇧 / 🇪🇸

If you have any questions or suggestions, feel free to reach out to me:

- <a href="https://github.com/Cicker21/Sello/issues">Issues</a>
- <a href="https://discord.com/">Discord: Cicker</a>
