# RemotePlayCino 0.17.0 para Windows x64

Consulta las [novedades de conexión y perfiles de teclado](../docs/release-0.17.0.md).

El invitado puede elegir **Teclado como mando** y cambiar las 24 asignaciones en **Ajustar botones…**. Consulta la [guía y las teclas iniciales](../docs/release-0.16.3.2.md).

Aplicación portable de pantalla, audio y mandos mediante QUIC. El anfitrión controla la admisión y los permisos individuales de mando, teclado y mouse. El vídeo se codifica con FFmpeg; el audio usa PCM estéreo de 48 kHz. La reconexión puede recuperar una autorización temporal mientras el anfitrión siga activo; expulsar al invitado revoca su autorización.

El cliente admite mandos Xbox, PlayStation y Nintendo mediante SDL/XInput, Switch 2 Pro por USB, Joy-Con individuales y parejas L + R. La identidad y los sensores disponibles viajan por QUIC; NextSync recibe identidad y movimiento por UDP local (48125) por dispositivo ViGEm y por las ranuras XInput 0–3. La disponibilidad real de sensores y vibración depende del dispositivo, su conexión y el programa que lo gestione.

El anfitrión crea únicamente Xbox 360 virtuales mediante ViGEmBus. Hay ocho plazas; XInput expone cuatro. NextSync local puede leer los Xbox adicionales por xusb. Los modos DS4 virtual y NextSync directo fueron retirados; no existe selector de salida por invitado. Consulta [ocho mandos y limitaciones](../docs/release-0.16.1.md) y [parejas de Joy-Con](../docs/joycon-pareja-0.14.5.md).

Parsec puede coexistir. No se filtran entradas duplicadas entre aplicaciones; usa una sola ruta por jugador.

## Uso portable

Ejecuta `RemotePlayCino.exe` desde una carpeta con permiso de escritura. El EXE incluye las dependencias y las prepara junto al programa. Las preferencias están en `Datos`; conserva esa carpeta al actualizar. Para compartir una copia limpia entrega únicamente el EXE y su `.sha256`.

El anfitrión pulsa Compartir pantalla y proporciona dirección, puerto UDP (predeterminado 48123) y código. El invitado conecta desde Cliente y selecciona su mando. Las conexiones por Internet requieren una ruta válida en router y firewall. No se instalan drivers ni se cambian reglas automáticamente durante una compilación.

## Compilación local

Desde la carpeta superior de los proyectos:

```powershell
./Compilar.ps1 -Proyecto RemotePlayCino
```

O desde este proyecto:

```powershell
./remote-play/Compilar-portable.ps1
dotnet test remote-play-tests/RemotePlay.Tests.csproj -c Release
powershell -NoProfile -File tests/Test-PortableBuildPaths.ps1
powershell -NoProfile -File tests/Test-PortableBuildFailure.ps1
```

El compilador automático verifica la versión y la huella de la entrega anterior antes de trasladar la carpeta completa con Datos. Si encuentra varias entregas, pide un destino explícito. Tras validar el reemplazo elimina la copia temporal del ejecutable anterior.

Las dependencias SDL deben existir en `build/native/sdl3-3.4.20/`. `-DependenciesDirectory` permite indicar la carpeta con msquic, SDL y FFmpeg; la `msquic.dll` publicada procede siempre del runtime de .NET fijado en el script. La publicación limpia contiene solo `RemotePlayCino.exe` y `RemotePlayCino.exe.sha256`; el ZIP interno del payload no es una entrega pública. Antes de una Release revisa los archivos, las licencias y las notas; no publiques perfiles ni registros personales.

La copia local auditada usa SDL 3.4.20, MsQuic 2.5.12 (incluido en .NET 10.0.16) y FFmpeg git `01ca75d350` del 19 de noviembre de 2026. El flujo CI de GitHub fija FFmpeg 9.0.2 y el SDK 10.0.405; una compilación de CI puede contener dependencias distintas y tener otro SHA-256. Las versiones y huellas reales deben comprobarse en cada entrega.
