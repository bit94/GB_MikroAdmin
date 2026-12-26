# GB.MikroAdmin

Aplicación .NET MAUI con MVVM para administrar tickets de internet por tiempo en un MikroTik
vía API. Incluye un **modo simulado** para trabajar en la interfaz sin router y un adaptador
`tik4net` centralizado.

## Estructura

| Proyecto | Marco | Contenido |
|---|---|---|
| `src/GB.MikroAdmin` | `net10.0-android`, `net10.0-windows` | Interfaz MAUI, ViewModels, almacenamiento seguro |
| `src/GB.MikroAdmin.Core` | `net10.0` | Modelos y lógica pura: conversión de tiempos RouterOS, generación de lotes, estados de expiración |
| `tests/GB.MikroAdmin.Tests` | `net10.0` | Pruebas de la lógica pura y del transporte con una sesión falsa |

La lógica vive en `Core` para que las pruebas corran rápido y sin depender de Android o Windows.

## Seguridad

Las credenciales se guardan únicamente en `SecureStorage`, nunca en código ni en preferencias
planas. El modo real exige API-SSL/TLS (normalmente el puerto `8729`). Configure en RouterOS un
certificado de confianza y `api-ssl`; no exponga la API normal (`8728`) a Internet. Restrinja el
servicio con firewall o VPN y use una cuenta con privilegios mínimos.

La validación se aplica al mismo socket API-SSL que autentica las credenciales: se exige una
cadena de confianza, un nombre (SAN/CN) que coincida con el host y consulta de revocación en
línea. Los certificados autofirmados, vencidos o con nombre incorrecto se rechazan de forma
cerrada. Para IPs, el certificado debe incluir esa IP en su SAN. Como defensa adicional se
recomienda usar VPN (WireGuard/IPsec), firewall, y permitir exclusivamente la CA corporativa.

## Ejecutar

```powershell
dotnet restore
dotnet build src/GB.MikroAdmin/GB.MikroAdmin.csproj -f net10.0-windows10.0.19041.0
dotnet test tests/GB.MikroAdmin.Tests/GB.MikroAdmin.Tests.csproj
```

Active **Modo simulado** en la pantalla de conexión para probar altas, bajas, perfiles e
interfaces sin tocar ningún equipo. El simulador calcula el consumo con el reloj real, así que el
tiempo restante de los tickets avanza de verdad.

## Descargar e instalar el APK

Descarga directa de la última versión firmada:

<https://github.com/bit94/GB_MikroAdmin/releases/latest/download/GB-MikroAdmin.apk>

También puedes abrir la página de [releases](https://github.com/bit94/GB_MikroAdmin/releases) y
entrar en la versión más reciente. El APK requiere Android 8.0 o superior. En el teléfono permite
instalar apps de origen desconocido para el navegador o gestor de archivos y abre el APK descargado.
Las versiones siguientes se instalan encima sin borrar los datos, siempre que estén firmadas con la
misma llave. Si tienes instalada una compilación de depuración (`Debug`), desinstálala primero
porque está firmada con otra llave.

## Publicar una nueva versión

La versión se controla con `ApplicationDisplayVersion` y `ApplicationVersion` en
`src/GB.MikroAdmin/GB.MikroAdmin.csproj`.

### Al subir cambios a master o main (automático)

Cada push a `master` o `main` dispara el flujo **Publicar APK** con incremento `patch`: corre las
pruebas, incrementa la versión, compila y firma el APK, sube el commit del cambio de versión, crea
el tag `vX.Y.Z` y publica el release con el archivo `GB-MikroAdmin.apk`. El commit que genera el
propio flujo (`chore(release): ...`) no vuelve a disparar otra publicación.

En resumen, para publicar una nueva versión solo hay que hacer commit y push de los cambios a
`master` o `main`. Ten en cuenta que cualquier push a esas ramas publica una nueva versión `patch`,
aunque solo cambie documentación.

Para elegir `minor`, `major` o una versión exacta (como `1.2.3`), entra en el repositorio,
**Actions > Publicar APK > Run workflow**, selecciona el tipo o escribe la versión y ejecútalo.

La firma usa tres secretos del repositorio (**Settings > Secrets and variables > Actions**):

- `ANDROID_KEYSTORE_BASE64`: el keystore de release en base64.
- `ANDROID_KEYSTORE_PASSWORD`: su contraseña.
- `ANDROID_KEY_ALIAS`: `gb-mikroadmin`.

### Desde el PC (local)

La llave se guarda fuera del repositorio en `%USERPROFILE%\.gb-mikroadmin\`, junto con su
contraseña en `CONTRASENA.txt`. **Respalda ambos archivos**: si se pierden, no se podrán publicar
actualizaciones que instalen encima de la app existente.

1. `01-crear-firma.cmd`: crea la llave de firma (solo la primera vez).
2. `guardar-contrasena.ps1`: valida y guarda la contraseña para no teclearla en cada publicación.
3. `02-publicar-apk.cmd`: corre las pruebas, incrementa la versión, compila el APK Release firmado,
   lo deja en `artifacts\GB-MikroAdmin.apk` y publica el release en GitHub usando `gh`.

Opciones de `02-publicar-apk.cmd`:

- `-ReleaseType Patch|Minor|Major`: tipo de incremento (por defecto `Patch`).
- `-Version 1.2.3`: fija una versión exacta.
- `-SkipTests`: omite las pruebas (no recomendado).
- `-SkipUpload`: solo compila y deja el APK en `artifacts\GB-MikroAdmin.apk`.

El script necesita [GitHub CLI](https://cli.github.com/) con sesión iniciada (`gh auth login`).
La contraseña de firma también se puede pasar con `-KeyStorePassword` o con la variable de entorno
`GB_KEYSTORE_PASS`.

## Tickets y PIN

Cada ticket es un PIN de seis dígitos. En RouterOS se crea con ese valor como usuario y con la
contraseña vacía, que es lo que espera la pestaña PIN del portal actual (MikroThemes): envía el PIN
como usuario y calcula el reto CHAP con contraseña vacía. El cliente final solo ve y usa el PIN.
El alta equivale a:

```routeros
/ip hotspot user add name=123456 password="" profile=limitado limit-uptime=1h
```

El portal actual ya admite el acceso con PIN y lo deja activado por defecto: no hace falta
reemplazar `login.html` ni tocar el perfil del hotspot. Si el portal muestra los campos Usuario y
Contraseña, usa el PIN como usuario y deja la contraseña vacía. Los tickets antiguos creados con
contraseña igual al PIN siguen funcionando.

Las exportaciones muestran solo el PIN: el CSV usa las columnas `PIN;Perfil;Duracion;DuracionTexto;Creado`.

## Modo de tiempo del ticket

Al abrir «Datos del ticket» se elige cómo cuenta el tiempo del lote:

- **Tiempo corrido (por defecto):** el reloj empieza al generar el lote, aunque el cliente aún no
  se haya conectado. El vencimiento se programa en RouterOS con un scheduler de una sola ejecución
  que deshabilita los usuarios del lote al cumplirse la duración.
- **Guardar tiempo:** solo se descuenta mientras el ticket tiene una sesión activa; al
  desconectarse se pausa y conserva el tiempo restante.
- **Fecha específica:** el lote deja de funcionar en la fecha y hora locales elegidas, también
  mediante un scheduler de RouterOS. Se mantiene además el límite de duración del perfil.

RouterOS 6 no trae fecha de vencimiento para usuarios de Hotspot. Para los modos con reloj cada
usuario guarda en su comentario el marcador `GBEXP:<lote>:<instante>` y el scheduler lo busca para
deshabilitarlo, cortar sus sesiones activas y borrarse a sí mismo.

## Red Wi-Fi del ticket

Al abrir «Datos del ticket», la aplicación propone el nombre de la red Wi-Fi actual del
dispositivo, sin el sufijo `_PA01`. En Android el sistema exige permiso de ubicación para
entregarlo; si no se concede o la ubicación está apagada, se conserva la última red usada o se
rellena `GB_nextGen`. El campo siempre se puede corregir antes de generar el lote.

## Duración de los tickets

La duración del ticket se guarda en el `session-timeout` del perfil de Hotspot, que es el campo
nativo de RouterOS para el tiempo máximo de sesión. Al crear o editar un perfil desde la aplicación
se escribe automáticamente; los perfiles sin `session-timeout` (o con `none`) no tienen duración y
no permiten generar lotes hasta que se les asigne una. Los perfiles antiguos que tengan el marcador
`GBM:voucher-duration=<duración>` en el comentario se siguen leyendo como respaldo.

Las duraciones se aceptan como `HH:MM:SS` o en formas cortas al estilo RouterOS (`7d`, `12h`,
`90m`). Internamente se descomponen en semanas, días, horas, minutos y segundos, porque RouterOS
no admite que una sola unidad desborde su ámbito.

## Avisos y registro

La interfaz muestra solo el último error o aviso accionable; los mensajes de éxito, información y
diagnóstico se guardan en `logs/actividad-AAAA-MM-DD.log` (carpeta de datos de la aplicación). El
aviso en pantalla se limpia al cambiar de página o iniciar una nueva operación.

## Documentación

- [`CHANGELOG.md`](CHANGELOG.md) — qué cambió y por qué.
- [`ROADMAP.md`](ROADMAP.md) — fases de trabajo, pendientes y notas de operación.
