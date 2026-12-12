# Pareja de Joy-Con en el cliente — 0.14.5

## Fallos encontrados y alcance

`ControllerInput.Publish` construía parejas antes de aplicar la identidad de NextSync.
Además, `NextSyncIdentity.NamedPad` conservaba `Identity` pero no exponía el lado en
`JoyCon`, que es lo que usa `JoyConPair.Discover`. Dos mitades Xbox identificadas
por NextSync nunca podían formar una pareja en RemotePlayCino.

Ahora la identificación precede al agrupamiento. Las mitades virtuales publican su
lado y se mantienen las entradas individuales, además de la opción L + R. Una
entrada ya combinada no se trata como otra mitad. No se cambia automáticamente la
elección individual del usuario: debe seleccionar L + R para enviarlas juntas.

La enumeración también recupera mediante XInput las ranuras Nintendo publicadas
por NextSync que SDL no representa. Solo recupera ranuras publicadas, conectadas y
ajenas a la propia salida de RemotePlayCino; no añade indiscriminadamente todos los
Xbox. Los dispositivos SDL de tipo Xbox One también pueden usar esa identificación.

Los informes para pareja deshacen la posición horizontal de las salidas individuales
de NextSync antes de combinar sticks y botones. Esta conversión corresponde al
mapa predeterminado de NextSync; para conservar remapeos individuales personalizados,
conviene unir primero los Joy-Con en NextSync y seleccionar su única salida combinada.
Los sensores de pareja se leen en su marco vertical desde la memoria compartida,
sin aplicarles el giro lateral de un mando individual.

## Verificación

- La nueva prueba de pareja de mitades virtuales falló antes de la corrección.
- Pasaron 35 pruebas enfocadas de Joy-Con, identidad, sensores y puente de movimiento.
- Se comprueban ambos sticks, botones, selección de generación, desaparición de una
  mitad, identidad de pareja, antigüedad de sensores y exclusión de ranuras ya presentes.
- No hay acceso al Bluetooth ni al inventario del PC del invitado. No se confirma
  una reconexión física ni que este sea el único motivo de que falte el derecho.
  Si Windows/NextSync tampoco recibe el derecho, RemotePlayCino no puede inventar esa entrada.

## Entrega y uso

Portable sin ZIP: `dist/RemotePlayCino-JoyCon/RemotePlayCino.exe`, versión 0.14.5.
El compilador usa un destino separado para no limpiar las versiones ni los datos
de la sesión anfitriona que sigue abierta. El EXE contiene las dependencias portables.

El invitado debe usar esta versión, conectar ambos Joy-Con y elegir L + R en
Vista Cliente. Si los gestiona NextSync, debe activar la salida Xbox de ambos
(o unirlos allí). La restauración BARROT y el motor de NextSync no se modifican.
