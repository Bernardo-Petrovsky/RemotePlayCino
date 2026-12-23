# Firma de las actualizaciones

La huella SHA-256 está en GitHub junto al EXE. Quien entre en la cuenta puede cambiar los dos. La firma lo evita: el programa solo acepta un EXE firmado con la clave privada del autor, que nunca está en GitHub.

## Una sola vez

1. Ejecuta `tools/Crear-clave.ps1` y elige una contraseña de 12 caracteres o más.
2. Guarda una copia de `%USERPROFILE%\.remoteplaycino\clave-de-publicacion.pem` en otro lugar seguro. Si se pierde, los programas ya instalados no aceptarán más actualizaciones y habrá que descargarlas a mano.
3. Sube a GitHub el cambio de `remote-play/UpdateKey.cs`. Contiene solo la clave pública.

## En cada versión

1. Descarga el EXE del borrador de la Release.
2. Ejecuta `tools/Firmar-publicacion.ps1 -Ejecutable ruta\RemotePlayCino.exe`.
3. Sube `RemotePlayCino.exe.sig` al borrador y publícalo.

La versión que incorpora la clave todavía se instala desde versiones que solo miran la huella. A partir de ella, una versión sin firma no se instala. Esta firma no es Authenticode: Windows puede seguir mostrando «editor desconocido».
