# RemotePlayCino 0.16.2

Actualización de seguridad recomendada para anfitriones e invitados. No cambia las funciones ni el protocolo.

## Novedades

- Incluye .NET 10.0.16, que corrige CVE-2026-135352, un fallo de QUIC que puede permitir ejecutar código a través de la red. El [aviso de Microsoft](https://github.com/dotnet/runtime/security/advisories/GHSA-xgmw-vgg5-rr4v) incluye las versiones 10.0.0 a 10.0.15; RemotePlayCino 0.16.1 lleva la 10.0.2.
- La `msquic.dll` pasa a la versión 2.5.12 del mismo runtime. El compilador portátil ya no la copia de una entrega anterior.

Actualizar Windows no corrige una copia ya descargada, porque el EXE incluye su propio .NET. Hay que sustituir el EXE.

## Actualizar

Cierra la transmisión, usa la actualización de la aplicación o sustituye RemotePlayCino.exe, y conserva tu carpeta Datos. RemotePlayCino.exe.sha256 sirve para comprobar la descarga; el ejecutable no tiene firma Authenticode.

## Pruebas

En el Windows de GitHub pasaron las 99 pruebas unitarias, las de recuperación de vídeo y QUIC, y 104 sesiones QUIC locales con ocho invitados simulados. Sigue pendiente comprobar esta versión con un invitado real, con imagen, sonido y mando físico.
