# RemotePlayCino 0.16.3

- El visor dispone de diez intentos para reconectar tras un corte. Un fotograma congelado ya no reinicia por sí solo el contador.
- El diagnóstico registra la duración de la sesión y el tipo de interrupción.
- El actualizador verifica la firma del autor y la integridad del paquete. Protege la carpeta `Datos` y revierte la sustitución si falla la instalación o detecta un error al arrancar.
- Se corrigió el cierre del simulador QUIC y se añadió una prueba local con ocho invitados.

Conserva la carpeta `Datos` al actualizar. La firma de actualización se utiliza para verificar futuras descargas desde la aplicación. Windows puede seguir mostrando el aviso de editor desconocido.

La prueba de una hora usó mandos en memoria y tráfico local. No mide Bluetooth ni la calidad de una conexión por Internet.
