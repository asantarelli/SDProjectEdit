<h1 align="center">SDProjectEdit</h1>

<p align="center">
  <strong>Editor de proyectos multi-DLL de Clarion</strong><br>
  Mirá y editá la configuración de build de los <code>.cwproj</code> de todo un solution
  desde un solo lugar, con la misma nomenclatura que el IDE.
</p>

<p align="center">
  <a href="https://github.com/asantarelli/SDProjectEdit/actions/workflows/build.yml"><img alt="build" src="https://github.com/asantarelli/SDProjectEdit/actions/workflows/build.yml/badge.svg"></a>
  <a href="https://github.com/asantarelli/SDProjectEdit/releases/latest"><img alt="release" src="https://img.shields.io/github/v/release/asantarelli/SDProjectEdit?label=descargar"></a>
  <a href="LICENSE"><img alt="licencia" src="https://img.shields.io/badge/licencia-MIT-blue.svg"></a>
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Windows" src="https://img.shields.io/badge/Windows-x64-0078D6">
</p>

---

- [El problema](#el-problema)
- [Instalación](#instalación)
- [Arranque rápido](#arranque-rápido)
- [Por qué no usa Common.props](#por-qué-no-usa-commonprops)
- [La nomenclatura es la del IDE](#la-nomenclatura-es-la-del-ide)
- [Qué se puede editar y qué no](#qué-se-puede-editar-y-qué-no)
- [Comandos](#comandos)
- [Seguridad de la edición](#seguridad-de-la-edición)
- [Compilar desde el código](#compilar-desde-el-código)

## El problema

Un multi-DLL de Clarion son 15, 20 o 30 `.cwproj`, cada uno con su propia copia de las mismas
opciones de compilación. Cambiar un setting para todo el solution significa abrir el diálogo de
propiedades 30 veces. Y con el tiempo aparece **drift**: proyectos que quedaron con valores
distintos sin que nadie lo decidiera, y que nadie nota hasta que algo falla raro en producción.

Esta herramienta hace dos cosas: **te muestra qué proyecto se salió de la línea**, y **escribe un
valor en todos de una sola vez**.

## Instalación

Bajá `SDProjectEdit.exe` de [la última release](https://github.com/asantarelli/SDProjectEdit/releases/latest).
Es un solo archivo autocontenido — **no necesita .NET instalado**.

## Arranque rápido

```bash
SDProjectEdit.exe X:\MiSolution
```

Abre la ventana con el solution ya analizado. Sin argumentos, elegís la carpeta desde la ventana.

En la grilla ponés el valor que querés en la columna **«Poner en todos»**, destildás los proyectos
que quieras dejar como están, y Aplicar. El panel inferior te dice para qué sirve cada opción en
Clarion y qué conviene elegir.

Desde la consola:

```bash
# Ver qué hay y qué difiere entre proyectos. No escribe nada.
SDProjectEdit.exe analizar X:\MiSolution

# Escribir un valor en todos los .cwproj.
SDProjectEdit.exe set X:\MiSolution Release:GenerateMap=True --dry-run
SDProjectEdit.exe set X:\MiSolution Release:GenerateMap=True --yes

# Dejando un proyecto afuera.
SDProjectEdit.exe set X:\MiSolution Release:vid=off --excepto SDGI0 --yes
```

> [!IMPORTANT]
> Después de editar, corré un **Rebuild Solution** completo (no Compile incremental).

## Por qué no usa Common.props

La idea obvia para centralizar configuración en MSBuild es un `Common.props` compartido que cada
`.cwproj` importa. **Con Clarion no funciona, y vale la pena saber por qué antes de intentarlo.**

El IDE de Clarion reescribe el `.cwproj` entero cada vez que guardás el diálogo de propiedades de
un proyecto. Al reescribirlo **descarta el `Import`**, porque no lo conoce. Desde ese momento ese
proyecto deja de recibir la configuración común — y nada lo avisa. Peor: como el diálogo tampoco
evalúa el `Import`, te muestra sus propios defaults en vez de los valores heredados, y los escribe
al archivo como si fueran tuyos.

O sea que basta con editar un proyecto para cualquier cosa —agregar un símbolo de compilación
condicional, cambiar el icono— para que ese proyecto se desincronice del resto en silencio.

La versión 1.0 de esta herramienta usaba ese enfoque. Se descartó después de verlo pasar en un
solution real de 15 proyectos.

**Por eso los valores se escriben literalmente en cada `.cwproj`.** Es lo único que el IDE entiende
y respeta: cuando reescribe el archivo, conserva lo que encuentra. Se pierde la herencia en tiempo
de build, y a cambio nada pelea con el IDE.

Si tenés un solution migrado con la versión vieja, `analizar` te lo avisa y **`consolidar` te lo
desarma**:

```bash
SDProjectEdit.exe consolidar X:\MiSolution --dry-run
```

Escribe en cada `.cwproj` los valores que de verdad regían, saca el `Import` y borra el archivo
común. Lo delicado es la precedencia: gana el último asignado en orden de documento, así que un
`PropertyGroup` que quedó **antes** del `Import` lo pisa el común y uno que quedó **después** gana
sobre el común — y las dos cosas pueden pasar en el mismo archivo. Por eso cada `.cwproj` se
recorre en orden en vez de asumir una regla fija.

Consolidar preserva el **comportamiento**, no el texto. Si el archivo decía `check_stack=True` pero
regía `False`, queda `False`, y el reporte te lo muestra — ese es justamente el drift que el
`Import` tapaba. Cambiar valores es trabajo de `set`, en un segundo paso.

> [!IMPORTANT]
> **Cerrá Clarion antes de correr la herramienta.** El IDE mantiene los `.cwproj` cargados en
> memoria y los reescribe desde ahí al compilar o guardar, pisando lo que haya en disco. `set` y
> `consolidar` se niegan a escribir si lo detectan abierto.

## La nomenclatura es la del IDE

El `.cwproj` guarda `vid`, `check_index`, `line_numbers`. El diálogo del IDE muestra *Debug Info*,
*Index out of range*, *Add Line Number information to map*. Relacionar una cosa con la otra de
memoria es una pérdida de tiempo, así que la herramienta usa **las etiquetas del IDE**, agrupadas
por su pestaña y su recuadro:

```
=== Release ===
  [Compiling › Output › Debug Info:]
    Debug Info:          vid           Divergente   15/15   2 valores distintos
  [Compiling › Runtime Checks: › Index out of range]
    Index out of range   check_index   Uniforme     15/15   False
```

La tabla completa de equivalencias:

```bash
SDProjectEdit.exe propiedades
```

Incluye, para cada opción, qué hace en Clarion y qué conviene elegir. Por ejemplo, sobre
`Generate MAP`:

> Conviene tenerlo en True también en Release. El `.map` es un archivo aparte: no se distribuye con
> el ejecutable ni le agrega peso, y no cuesta nada en tiempo de ejecución. Sin él, un GPF reportado
> por un cliente es una dirección de memoria sin nombre.

La herramienta también conoce las dependencias entre opciones: `line_numbers` sin `GenerateMap` no
hace nada, y te lo dice — igual que el IDE, que deshabilita el casillero.

## Qué se puede editar y qué no

Al relevar, cada propiedad queda clasificada:

| Estado | Significado |
|---|---|
| **Uniforme** | Igual en todos los proyectos |
| **Divergente** | Presente en todos, con valores distintos |
| **Parcial** | Falta en uno o más proyectos |
| **Parcial + divergente** | Las dos cosas |
| **Por-proyecto** | Lista fija, nunca se edita en masa |

Editar en masa una propiedad **Parcial** se la agrega a los proyectos que no la tenían. El preview
lo marca como `(no estaba) -> Valor` antes de escribir nada.

### Nunca se editan en masa

`ProjectGuid` · `ProjectName` · `ProjectTypeGuids` · `AssemblyName` · `OutputName` ·
`RootNamespace` · `ApplicationIcon` · `DefineConstants` · `Model` · `OutputType` · `CWOutputType` ·
`TargetName` · `Configuration` · `Platform` · `RedirectionFile` · `SolutionDir` · `ProjectView` ·
`AppGenAppFile` · `DictionaryFile`

`DefineConstants` es la crítica: define, para cada librería, si este proyecto la usa como DLL o la
linkea adentro. Es distinta en cada proyecto por definición y tocarla en masa rompe el link del
solution entero. Tampoco se toca ningún `ItemGroup` (`Compile`, `Library`, `FileDriver`,
`ProjectReference`, `None`).

## Comandos

```
SDProjectEdit                                   Abre la ventana.
SDProjectEdit gui [<path>]                      Abre la ventana con ese solution cargado.
SDProjectEdit <comando> <path> [opciones]

Comandos
  analizar    Relevamiento de todos los .cwproj, agrupado igual que el diálogo de
              propiedades del IDE, y detección de divergencias. No escribe nada.
  set         Escribe uno o más valores en TODOS los .cwproj del solution.
  consolidar  Absorbe un Common.props heredado: escribe en cada .cwproj los valores que de
              verdad regían, saca el Import y borra el archivo común. Verifica que el
              comportamiento no cambie antes de escribir.
  propiedades Tabla de equivalencias con el diálogo del IDE. No lleva <path>.

Asignaciones de 'set' (Ambito es 'general' o el nombre de la Configuration)
  Ambito:Propiedad=Valor    Release:GenerateMap=True, general:stack_size=32768, etc.
                            Si la propiedad no está en un proyecto, se agrega; si el
                            PropertyGroup de ese ámbito no existe, se crea.

Otras opciones
  --excepto P1,P2           Proyectos que quedan afuera, por nombre.
  --yes                     No pedir confirmación.
  --dry-run                 Muestra qué cambiaría sin escribir nada.
  --all                     Incluye .cwproj que están en disco pero no en el .sln.
  --recursive               Busca .cwproj también en subcarpetas.
  --no-backup               No copiar los originales a .sdprojectedit\backup\.
  --force                   Escribir aunque el IDE de Clarion esté abierto.

Códigos de salida: 0 ok · 1 error · 3 uso incorrecto
```

## Seguridad de la edición

Esta herramienta reescribe archivos de proyecto en los que trabaja gente. Las garantías:

- **Edición por líneas, no round-trip de XML.** Reserializar el `XDocument` reescribiría el escapado
  de entidades — `&gt;` dentro de `DefineConstants` volvería como `>` — generando diffs enormes en
  archivos que ni siquiera se querían tocar. Editando líneas puntuales, **todo lo demás queda byte a
  byte idéntico**. Se preservan BOM, CRLF, ausencia de declaración XML y ausencia de salto final,
  y la indentación de cada línea que se reemplaza.
- **Una propiedad sólo se toca si ocupa exactamente una línea y no trae `Condition` propia.** Si no,
  ese proyecto se saltea con el motivo a la vista, sin frenar al resto.
- **Un `PropertyGroup` con `Condition` que no se entiende se ignora por completo**, y se avisa.
- **Nada se escribe si algo falla.** Todo se construye y valida en memoria primero: cada archivo
  resultante se reparsea como XML y se confirma que cada propiedad quedó con el valor pedido. Si un
  solo archivo no pasa, **no se escribe ninguno**.
- **Backup automático** en `<raíz>\.sdprojectedit\backup\<timestamp>\`.
- **Idempotente.** Aplicar dos veces el mismo valor no cambia nada la segunda vez.

Todo esto está cubierto por la suite de tests, que arma solutions sintéticos con el formato físico
exacto que genera Clarion.

## Selección de proyectos

Si hay un `.sln` en la raíz, se trabaja sobre los `.cwproj` que ese `.sln` referencia. Un `.cwproj`
que esté en disco pero fuera del `.sln` se reporta como aviso y queda excluido; `--all` lo incluye.
`--recursive` busca también en subcarpetas.

## Compilar desde el código

```bash
dotnet build
dotnet test
dotnet publish src/SDProjectEdit.App/SDProjectEdit.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

No hace falta tener Clarion instalado: los tests arman solutions sintéticos en carpetas temporales.

```
src/SDProjectEdit.Core/     lógica, sin dependencias de UI
  Io/                       carga y escritura preservando formato
  Analysis/                 relevamiento y clasificación de divergencias
  Planning/                 plan de edición en masa y su ejecución
  Reporting/                render de texto, compartido por CLI y GUI
src/SDProjectEdit.App/      ejecutable
  Cli/                      modo línea de comandos
  Ui/                       ventana WinForms
tests/                      xUnit sobre Core
```

Si la ventana falla al arrancar, el detalle queda en `%LOCALAPPDATA%\SDProjectEdit\crash.log`.

---

[Contribuir](CONTRIBUTING.md) · [Changelog](CHANGELOG.md) · [Licencia MIT](LICENSE)
