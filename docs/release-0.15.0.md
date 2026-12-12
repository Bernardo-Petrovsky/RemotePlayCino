# RemotePlayCino 0.15.0 — borrador de Release

Pendiente de aprobación y publicación. Destino: Windows x64, formato portable, EXE y SHA-256.

## Cambios comprobados

- Hasta ocho invitados con un Xbox 360 virtual por invitado mediante ViGEmBus. Se conserva el límite de vídeo 1440p/60 FPS desde cuatro invitados. XInput expone cuatro mandos; NextSync local incluye lectura xusb para los adicionales.
- Correcciones para formar parejas L + R de Joy-Con identificados por NextSync y recuperar sus ranuras publicadas cuando SDL no las representa. Se conservan las entradas individuales.
- Compilación portable compatible con carpetas con espacios y guiones. Reutiliza la carpeta que contiene el perfil, verifica todas las dependencias y licencias, valida la versión y la copia antes de reemplazar el EXE y conserva un respaldo del anterior.
- Los scripts no eliminan entregas, perfiles ni diagnósticos anteriores. La carpeta de publicación contiene únicamente el EXE y su huella.
- Diagnósticos reparados: rutas parametrizadas para FFmpeg y comparación de decodificación; arnés de vídeo compatible con el tipo de captura actual. Bloqueos NuGet separados para compilación normal y portable, y regresiones incorporadas al flujo de Windows.
- Sincronización preparada de las fuentes públicas 0.12.3 con el código local 0.15.0. El conjunto incluye identidad y sensores por QUIC, vibración estándar, reconexión con autorización temporal, métricas por invitado y control de volumen del cliente. Esta lista describe el contenido actual; no implica que todas esas funciones sean nuevas respecto al binario 0.14.3.

## Compatibilidad y límites

No se incluyen los modos DS4 virtual, NextSync directo ni el selector de salida por invitado. Se mantienen los mandos PlayStation como entrada del cliente. El puente de identidad y movimiento a NextSync utiliza UDP local 48125 y únicamente las ranuras XInput 0–3. Parsec puede coexistir, pero no hay deduplicación de entradas entre aplicaciones.

La ruta local conserva su FFmpeg git `01ca75d350` del 19 de noviembre de 2026. La compilación preparada con el flujo CI fija FFmpeg 9.0.2, SDL 3.4.20, runtime .NET 10.0.2 y SDK 10.0.100. Sus binarios y huellas difieren; se debe adjuntar un único par EXE/SHA-256 de la compilación elegida. Ambos ejecutables siguen sin firma Authenticode.

## Validación

Pasan 63 pruebas xUnit, 17 comprobaciones de rutas, una prueba de fallo de compilación con compilador simulado, seis pruebas QUIC de recuperación y siete diagnósticos de vídeo con fuentes simuladas. También pasan la creación y retirada explícita de ocho Xbox virtuales y la reanudación/revocación de autorización por QUIC local. La extracción portable verifica las siete dependencias y conserva un perfil de prueba; los tres archivos del perfil real conservan sus hashes.

Quedan pendientes ocho invitados en equipos reales, ocho entradas diferenciadas en un juego y NextSync, ocho BARROT en Switch 2, vibración y reconexión de mandos físicos, pruebas de Parsec y rendimiento sostenido por Internet. No se han medido nuevas mejoras de latencia, CPU o GPU.

La etiqueta de la próxima Release debe apuntar al nuevo commit de fuentes. No reutilizar ni cambiar los binarios ni las etiquetas de Releases anteriores.
