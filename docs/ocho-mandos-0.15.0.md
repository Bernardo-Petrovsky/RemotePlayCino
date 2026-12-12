# Ocho mandos en RemotePlayCino 0.15.0

Estado verificado contra el código local el 12 de diciembre de 2026. Esta guía sustituye las notas de los modos retirados.

El anfitrión admite hasta ocho invitados y crea un Xbox 360 virtual por invitado mediante ViGEmBus. Los cuatro primeros pueden recibir ranura XInput. El NextSync local incluye `xusb_pads.py` para leer los mandos adicionales directamente del controlador xusb. Un juego que solo lea XInput seguirá limitado a cuatro mandos.

Los modos «DualShock 4 virtual», «NextSync directo» (RPD1) y el selector de salida individual ya no están implementados. La compatibilidad con mandos PlayStation como entrada del invitado se mantiene mediante SDL.

El puente a NextSync envía identidad RPI1 y movimiento RPM1 por UDP local al puerto 48125. `MotionBridge.Send` y `SendIdentity` aceptan únicamente las ranuras 0–3; no se confirma movimiento de los jugadores 5–8. La vibración estándar de los Xbox virtuales vuelve por QUIC al mando del invitado compatible; el modo directo retirado no tiene retorno de vibración.

Cada invitado elige su mando o pareja de Joy-Con en Cliente. Parsec puede seguir funcionando, pero no existe deduplicación entre aplicaciones: seleccionar el mismo mando en ambas puede duplicar entradas. Conviene usar una sola ruta por jugador.

Se conserva la protección de video 1440p/60 FPS desde cuatro invitados. Ocho invitados requieren recursos de red y codificación suficientes; la capacidad de ocho mandos no garantiza ocho streams a cualquier calidad.

Validación de esta revisión: 63 pruebas xUnit; repetición explícita de las tres pruebas de ocho plazas con creación y retirada de ocho Xbox virtuales en ViGEmBus. Esta última comprueba conexión y escritura, no ocho lecturas independientes en un juego. También pasan seis pruebas de recuperación QUIC y siete diagnósticos de vídeo con fuentes simuladas.

Pendiente: ocho invitados en equipos reales, lectura diferenciada de los ocho mandos en un juego y en NextSync, ocho salidas BARROT con Switch 2, vibración física y reconexión de Joy-Con físicos.

Guía del puente y restauración: `../../NextSync/docs/ocho-mandos.md`.
Portable actual: `../dist/RemotePlayCino V 0.15.0/RemotePlayCino.exe`, sin ZIP de entrega.
