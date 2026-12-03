# Changelog

Formato basado en [Keep a Changelog](https://keepachangelog.com/es-ES/1.1.0/).
Versionado según [SemVer](https://semver.org/lang/es/).

## [No publicado]

## [2.1.0] — 2026-12-03

### Agregado

- **Comando `consolidar`**: absorbe un `Common.props` heredado. Escribe en cada `.cwproj` los
  valores que de verdad regían, saca el `Import` y borra el archivo común.

  El punto delicado es la precedencia: en MSBuild gana el último asignado en orden de documento,
  así que un `PropertyGroup` que quedó **antes** del `Import` lo pisa el común, y uno que quedó
  **después** gana sobre el común — y las dos cosas pueden pasar en el mismo archivo. Por eso cada
  `.cwproj` se recorre en orden en vez de asumir una precedencia fija.

  Consolidar preserva el **comportamiento**, no el texto: lo que compilaba con un valor sigue
  compilando con ese valor, aunque el archivo dijera otra cosa. El reporte muestra justamente esos
  casos, que son drift silencioso. Antes de escribir, cada archivo resultante se reevalúa y tiene
  que dar exactamente los mismos valores efectivos; si uno solo difiere, no se escribe nada.

  También sube el `PropertyGroup` general al principio: con un `PropertyGroup` condicional al tope,
  el build de Clarion no resuelve el `OutputName` del proyecto referenciado y el link falla
  buscando un `.lib` con el nombre del `.cwproj`.

- **Detección del IDE abierto**: `set` y `consolidar` se niegan a escribir si Clarion está
  corriendo. El IDE mantiene los `.cwproj` en memoria y los reescribe desde ahí al compilar o
  guardar, así que pisa lo que se haya escrito en disco y los cambios se pierden sin aviso.
  `--force` lo saltea.

- En la ventana, botón **Consolidar Common.props**, que se enciende y marca cuántos proyectos lo
  importan cuando detecta alguno, y lo avisa en la barra de estado.

### Corregido

- **`set` ya no toca proyectos que importan un `Common.props`.** Según dónde cayera el `Import`,
  el valor escrito podía quedar pisado por el archivo común: la herramienta reportaba haber escrito
  un valor y el efectivo era otro. Ahora bloquea y deriva a `consolidar`.
- **Al crear un `PropertyGroup` que faltaba, se insertaba después del último `PropertyGroup` sin
  mirar si había un `Import` más abajo**, con lo que el grupo nuevo quedaba antes del `Import` y el
  común lo pisaba.
- **`--version` devolvía `1.0.0` aunque la release publicada fuera la 2.0.0.** Estaba escrito a
  mano; ahora se lee del ensamblado.

## [2.0.0] — 2026-11-30

### Cambiado — se abandona Common.props

La centralización en un `Common.props` importado por cada `.cwproj` **no funciona con Clarion** y
se retira por completo. El IDE reescribe el `.cwproj` entero cada vez que se guarda el diálogo de
propiedades de un proyecto, y al reescribirlo descarta el `Import` porque no lo conoce. Desde ese
momento ese proyecto deja de recibir la configuración común sin que nada lo avise; y como el
diálogo tampoco evalúa el `Import`, muestra sus propios defaults y los escribe al archivo.

Basta con editar un proyecto para cualquier cosa —un símbolo de compilación condicional, el
icono— para desincronizarlo del resto. Se verificó en un solution real de 15 proyectos, donde los
15 habían perdido el `Import`.

Ahora los valores se escriben **literalmente en cada `.cwproj`**, que es lo único que el IDE
conserva al reescribir. Se pierde la herencia en tiempo de build; se gana que nada pelee con el IDE.

- `set` pasa a escribir en todos los `.cwproj` del solution, con `--excepto` para dejar proyectos
  afuera, preview de qué cambia en cada uno y confirmación antes de tocar nada. Agrega la propiedad
  donde no estaba, y crea el `PropertyGroup` de la configuración si no existe.
- `plan`, `aplicar` y `verificar` se retiran; explican por qué al invocarlos.
- `analizar` avisa si encuentra proyectos que todavía importan `Common.props`.
- Se eliminan `MigrationPlan`, `MigrationExecutor`, `Verifier` y `CommonPropsFile`.

### Agregado — nomenclatura del IDE

Las propiedades se presentan con **las etiquetas del diálogo de propiedades de Clarion**, agrupadas
por su pestaña y su recuadro: `vid` se muestra como *Debug Info:* dentro de `Compiling › Output`.
El mapeo se extrajo del `.xfrm` embebido en `CWBinding.dll` de la instalación de Clarion y se
verificó contra capturas del diálogo real.

- Comando `propiedades`: tabla de equivalencias MSBuild ↔ IDE, con los valores válidos de cada una.
- **Ayuda por propiedad**: qué hace en Clarion y qué conviene elegir, con el compromiso concreto.
  En la ventana es un panel que sigue a la selección; en consola sale con `propiedades`.
- La ventana se reorganizó entera: grilla ordenada como el diálogo del IDE, columna «Poner en
  todos» con combo cuando la propiedad tiene valores fijos, lista de proyectos con tilde para
  excluir, y pestaña de equivalencias.
- `analizar` agrupa el relevamiento por configuración, pestaña y recuadro.
- Icono propio, en el ejecutable y en la ventana.

### Corregido

- **`line_numbers` estaba mal documentado.** Decía "números de línea en el ejecutable"; son números
  de línea **en el archivo `.map`**, y sin `GenerateMap` no hacen nada — el IDE directamente
  deshabilita el casillero. La herramienta ahora lo avisa.
- **`vid` admite `min`**, no sólo `full` y `off`.
- `DebugSymbols`, `DebugType`, `dep` y `dynamic_base` quedan marcadas como ausentes del diálogo del
  IDE. Las dos últimas, además, no las lee el build de Clarion 11: son de Clarion 12.

## [1.0.0] — 2026-07-31

Primera versión.

### Agregado

- **Relevamiento** de todos los `.cwproj` de un solution, con tabla comparativa de propiedades
  contra proyectos.
- **Detección de divergencias** en cuatro categorías: uniforme, divergente, parcial y
  parcial + divergente. Nada divergente se unifica sin decisión explícita.
- **Migración a `Common.props`** con tres estrategias por propiedad: dejar por-proyecto, unificar,
  o unificar conservando overrides.
- **Reporte de cambios de comportamiento reales** antes de escribir: por proyecto y propiedad,
  valor anterior contra valor resultante.
- **Verificación** post-migración: `Common.props` válido, `Import` en el 100% de los `.cwproj`,
  orden de evaluación correcto, y ausencia de residuos inesperados.
- **Comando `set`** para editar `Common.props` después de migrar, avisando qué proyectos tienen
  un override local que anula el cambio.
- **Ventana WinForms** con grilla de decisiones, detalle por proyecto, editor de `Common.props`
  y las pestañas de relevamiento, plan y verificación.
- **CLI** con `analizar`, `plan`, `aplicar`, `verificar` y `set`, y exit codes
  (`0` ok, `1` error, `2` verificación fallida, `3` uso incorrecto).
- Backup automático en `.sdprojectedit\backup\<timestamp>\` antes de escribir.
- Log de fallos de arranque de la ventana en `%LOCALAPPDATA%\SDProjectEdit\crash.log`.

### Decisiones de diseño

- **El `Import` va después del PropertyGroup general**, no justo después de `<Project>`. Ese primer
  grupo es el que fija el default de `$(Configuration)`; importar antes deja las condiciones de
  `Common.props` sin evaluar cuando MSBuild se invoca sin pasar `Configuration`, y el proyecto
  compila con los defaults del compilador en silencio. Verificado con `dotnet msbuild -getProperty`.
  Se puede forzar la ubicación anterior con `--import-at project`.
- **Edición por líneas, no reserialización del XML.** Un round-trip por `XmlWriter` reescribe el
  escapado de entidades (`&gt;` dentro de `DefineConstants` volvería como `>`), ensuciando archivos
  que no se querían tocar. Se preservan BOM, CRLF, ausencia de declaración XML y ausencia de salto
  de línea final.
- **Nada se escribe si algo falla.** Todos los archivos resultantes se construyen y validan en
  memoria — reparseo del XML y confirmación de que las propiedades removidas no están y los
  overrides sí — antes de tocar el disco.

[No publicado]: https://github.com/asantarelli/SDProjectEdit/compare/v2.1.0...HEAD
[2.1.0]: https://github.com/asantarelli/SDProjectEdit/compare/v2.0.0...v2.1.0
[2.0.0]: https://github.com/asantarelli/SDProjectEdit/compare/v1.0.0...v2.0.0
[1.0.0]: https://github.com/asantarelli/SDProjectEdit/releases/tag/v1.0.0
