# Contribuir

## Compilar y probar

```bash
dotnet build
dotnet test
```

Para generar el ejecutable autocontenido:

```bash
dotnet publish src/SDProjectEdit.App/SDProjectEdit.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

Hace falta el SDK de .NET indicado en `global.json`. No hace falta tener Clarion instalado: los
tests arman solutions sintéticos en carpetas temporales.

## Estructura

```
src/SDProjectEdit.Core/     lógica, sin dependencias de UI
  Io/                       carga y escritura preservando formato
  Analysis/                 relevamiento y clasificación de divergencias
  Planning/                 plan de edición en masa y su ejecución
  Reporting/                render de texto, compartido por CLI y GUI
src/SDProjectEdit.App/      ejecutable (CLI + ventana)
tests/                      xUnit sobre Core
```

`Core` no referencia WinForms. Si una funcionalidad nueva necesita UI, la lógica va en `Core` y la
ventana solo la maneja.

## Reglas que no se negocian

Esta herramienta reescribe archivos de proyecto de gente que trabaja. Cuatro cosas no se relajan:

1. **Lo que no se edita queda byte a byte igual.** Nada de reserializar el `XDocument`. Si tocás la
   escritura, sumá un test que compare el archivo antes y después línea por línea.
2. **Nada se escribe si algo falla.** Los archivos se construyen y validan completos en memoria; si
   uno solo no pasa la validación, no se escribe ninguno.
3. **Nada se cambia sin mostrarlo antes.** El usuario ve qué proyecto pasa de qué valor a cuál, y
   confirma, antes de que se toque un archivo.
4. **Los valores van literales en cada `.cwproj`.** Nada de `Import`, `Common.props` ni ningún
   mecanismo de herencia de MSBuild: el IDE de Clarion los descarta al reescribir el archivo y
   desincroniza ese proyecto en silencio. Ver el CHANGELOG de la 2.0.

## Agregar una propiedad al catálogo

En [`PropertyCatalog.cs`](src/SDProjectEdit.Core/Model/PropertyCatalog.cs):

- Si es inherentemente por-proyecto (identifica al proyecto, o define qué linkea), va en
  `NeverUnify`. Ante la duda, va ahí: el costo de no editarla en masa es que sigue como está; el
  costo de editar de más es romper builds ajenos.
- Si el diálogo del IDE la expone, usá el helper `Ide(...)` y completá **la pestaña, el recuadro y
  la etiqueta literal** tal cual aparecen en pantalla, dos puntos incluidos. Esa correspondencia es
  el punto de la herramienta: si la etiqueta no coincide con lo que el usuario ve, no sirve.
  Verificala contra el diálogo real, no de memoria.
- Si no la expone, usá `Add(...)`: la ausencia de pestaña ya le comunica al usuario que esa
  propiedad no se puede tocar desde el IDE.
- La **descripción** dice qué es. La **guía** (`guidance`) dice qué conviene elegir y por qué,
  planteando el compromiso concreto — qué ganás y qué perdés con cada valor. Evitá la receta
  pelada tipo "True en Debug, False en Release" sin explicar el motivo.
- Si el IDE deshabilita el control cuando otra propiedad está apagada, declaralo con `dependsOn`.

Las propiedades que no están en el catálogo funcionan igual, como texto libre. El catálogo solo
mejora la experiencia de edición.

## Estilo

`.editorconfig` manda. `dotnet build /warnaserror` tiene que pasar limpio — los proyectos están con
`TreatWarningsAsErrors`.

Comentarios y mensajes al usuario en castellano; nombres de código en inglés salvo cuando se refieren
a conceptos del dominio Clarion.

Los tests se nombran describiendo el comportamiento esperado:
`Lo_que_no_se_edita_queda_byte_a_byte_igual`.

## Commits

Mensaje imperativo, en castellano, explicando el porqué cuando no es obvio. Si el cambio afecta el
comportamiento observable, actualizá `CHANGELOG.md` bajo `[No publicado]`.

## Publicar una versión

1. Mover lo de `[No publicado]` a una versión nueva en `CHANGELOG.md`.
2. Commit y tag: `git tag v1.1.0 && git push --tags`.
3. El workflow de release compila, corre los tests y publica el `.exe` con sus notas.
