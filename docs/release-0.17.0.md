# RemotePlayCino 0.17.0

Conexión más clara, reconexión automática y perfiles de teclado. Actualicen los dos equipos: volver a la sesión sin una segunda aprobación necesita esta versión en el anfitrión y en el invitado.

## Comprobar conexión (anfitrión)

- El botón **Comprobar conexión** revisa la IP de este PC, si el programa escucha en el puerto, el firewall de Windows y, si el router lo permite por UPnP, a qué equipo envía el puerto. Solo lee: no cambia nada.
- Si la IP guardada ya no es la de este PC, aparece un aviso con la dirección nueva. También avisa si cambia la IP para Internet mientras el programa está abierto.
- Mientras compartes cuenta los intentos que llegan. El contador registra intentos que llegan a la negociación QUIC. Si sigue en cero, revisa la dirección que compartiste, el router y el firewall. Para un invitado de otra red usa **Copiar Internet**.

## Errores claros (invitado)

- Distingue anfitrión sin respuesta, código incorrecto, rechazo, expulsión, sesión llena y versiones incompatibles. Avisa si se intentó entrar por Internet con una IP de red local.
- **Exportar diagnóstico** aparece tras un fallo. El informe no lleva IP, códigos, nombres ni rutas. El CSV de conexión añade causa, duración y error de red.

## Reconexión

- Si el anfitrión no responde al primer intento, se prueba dos veces más. Un código incorrecto o un rechazo no se reintentan.
- Tras un corte, la sesión vuelve sola. Si el PC se queda sin red, espera hasta 90 segundos a que regrese. El anfitrión sustituye la conexión anterior, sin repetir la aprobación ni duplicar el mando.

## Teclado como mando

- Hasta 20 perfiles, uno por juego, con sus teclas. El mapa actual se conserva como perfil **General**.
- Recorrido de cada stick y gatillo entre 10 y 100 %, y suavizado de los sticks entre 0 y 500 ms.
- **Probar teclas** muestra el resultado dentro del editor sin enviar nada al juego.

Para conservar los perfiles pulsa **Aplicar** y después **Guardar cambios**. Al actualizar, conserva la carpeta `Datos`.
