namespace SDProjectEdit.Core.Model;

public enum PropertyEditorKind
{
    Text,
    Boolean,
    Choice,
    Integer,
    Path,
}

/// <summary>
/// Pestaña del diálogo de propiedades del proyecto del IDE de Clarion.
/// <see cref="IdeTab.None"/> significa que el IDE no expone esa propiedad en ninguna pestaña:
/// existe en el .cwproj pero no se puede ver ni editar desde el diálogo.
/// </summary>
public enum IdeTab
{
    None,
    Application,
    Compiling,
    Debug,
    BuildEvents,
}

/// <summary>Metadatos de una propiedad conocida de un .cwproj de Clarion.</summary>
public sealed record PropertyInfo(
    string Name,
    string Label,
    PropertyEditorKind Kind,
    string Description,
    IReadOnlyList<string> Choices)
{
    /// <summary>Pestaña del diálogo del IDE donde aparece.</summary>
    public IdeTab Tab { get; init; } = IdeTab.None;

    /// <summary>Recuadro dentro de la pestaña, tal cual lo rotula el IDE.</summary>
    public string? IdeGroup { get; init; }

    /// <summary>Etiqueta literal del control en el IDE, con sus dos puntos si los lleva.</summary>
    public string? IdeLabel { get; init; }

    /// <summary>Posición dentro del diálogo, para poder listar en el mismo orden que el IDE.</summary>
    public int IdeOrder { get; init; }

    /// <summary>Propiedad de la que depende: el IDE deshabilita este control si aquélla está en False.</summary>
    public string? DependsOn { get; init; }

    /// <summary>
    /// Para qué sirve en la práctica y qué conviene elegir: el compromiso concreto entre prenderla
    /// y apagarla. Es lo que se muestra como ayuda al pararse sobre la propiedad.
    /// </summary>
    public string? Guidance { get; init; }

    /// <summary>Lo que el usuario lee en el IDE; si el IDE no la muestra, el nombre descriptivo.</summary>
    public string DisplayLabel => IdeLabel ?? Label;

    /// <summary>Ubicación completa en el diálogo, por ejemplo "Compiling › Output › Debug Info:".</summary>
    public string IdePath => Tab == IdeTab.None
        ? "(no está en el diálogo)"
        : string.Join(" › ", new[] { TabLabel(Tab), IdeGroup, IdeLabel }.Where(s => !string.IsNullOrEmpty(s)));

    public static string TabLabel(IdeTab tab) => tab switch
    {
        IdeTab.Application => "Application",
        IdeTab.Compiling => "Compiling",
        IdeTab.Debug => "Debug",
        IdeTab.BuildEvents => "Build Events",
        _ => "",
    };

    public static PropertyInfo Unknown(string name) =>
        new(name, name, PropertyEditorKind.Text, "Propiedad no catalogada; se trata como texto libre.", []);
}

/// <summary>
/// Catálogo de propiedades: cuáles son inherentemente por-proyecto, metadatos de edición, y
/// dónde encuentra el usuario cada una en el diálogo del IDE de Clarion. Lo que no está
/// catalogado se admite igual, como texto libre.
/// </summary>
public static class PropertyCatalog
{
    /// <summary>
    /// Propiedades inherentemente por-proyecto. Nunca se editan en masa: identifican al proyecto
    /// o definen qué linkea cada uno.
    /// </summary>
    public static readonly IReadOnlySet<string> NeverUnify = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ProjectGuid",
        "ProjectName",
        "ProjectTypeGuids",
        "AssemblyName",
        "OutputName",
        "RootNamespace",
        "ApplicationIcon",
        "DefineConstants",
        "Model",
        "OutputType",
        "CWOutputType",
        "TargetName",
        "Configuration",
        "Platform",
        "RedirectionFile",
        "SolutionDir",
        "ProjectView",
        "AppGenAppFile",
        "DictionaryFile",
    };

    private static readonly IReadOnlyList<string> BoolChoices = ["True", "False"];

    private static readonly Dictionary<string, PropertyInfo> Known =
        new(StringComparer.OrdinalIgnoreCase);

    private static int _orden;

    static PropertyCatalog()
    {
        // ---- Pestaña Application ----------------------------------------------------------
        Ide("OutputName", "Nombre del binario", PropertyEditorKind.Text,
            "Nombre del archivo que produce el proyecto, sin extensión.", [],
            IdeTab.Application, null, "Target Name:");

        Ide("OutputPath", "Carpeta de salida", PropertyEditorKind.Path,
            "Carpeta donde se deja el binario compilado.", [],
            IdeTab.Application, null, "Output Path:",
            guidance: "En un multi-DLL conviene que apunte al mismo lugar en todos los proyectos: " +
                      "el EXE tiene que encontrar las DLL al ejecutarse. '.\\' las deja junto al " +
                      ".cwproj, que es lo más común cuando todos los proyectos comparten carpeta.");

        Ide("OutputType", "Tipo de salida", PropertyEditorKind.Choice,
            "Qué produce el proyecto: ejecutable, DLL o librería estática.",
            ["WinExe", "Exe", "Library", "Lib"],
            IdeTab.Application, null, "Output type:");

        Ide("Model", "Modo de link del runtime", PropertyEditorKind.Choice,
            "Si el runtime de Clarion va en ClaRUN.dll o linkeado adentro. No define si este " +
            "proyecto es una DLL — eso lo decide Output type.",
            ["Dll", "Lib", "CustomDll"],
            IdeTab.Application, null, "Link Mode:",
            guidance: "En un multi-DLL va Dll: el runtime vive en ClaRUN.dll y todos los módulos lo " +
                      "comparten. Lib linkea el runtime dentro del binario y sirve para un EXE " +
                      "suelto que se distribuye solo, a costa de tamaño. Mezclar los dos modos entre " +
                      "proyectos del mismo solution trae problemas difíciles de diagnosticar, así " +
                      "que la herramienta no lo toca: se edita proyecto por proyecto y a conciencia.");

        Ide("ApplicationIcon", "Icono", PropertyEditorKind.Text,
            "Archivo .ico que se embebe en el binario.", [],
            IdeTab.Application, null, "Application Icon:");

        // ---- Pestaña Compiling · General --------------------------------------------------
        Ide("DefineConstants", "Símbolos de compilación condicional", PropertyEditorKind.Text,
            "Define qué librerías van en DLL y cuáles linkeadas. Varía por proyecto; nunca se unifica.", [],
            IdeTab.Compiling, "General", "Conditional Compilation Symbols:",
            guidance: "Acá viven los pares del tipo _ABCDllMode_=>1 que deciden, para cada librería, " +
                      "si este proyecto la usa como DLL o la linkea adentro. Es distinto en cada " +
                      "proyecto por definición, y tocarlo en masa rompe el link del solution entero. " +
                      "La herramienta no lo edita nunca: se cambia desde el IDE, proyecto por proyecto.");

        Ide("stack_size", "Tamaño de stack", PropertyEditorKind.Integer,
            "Tamaño del stack del hilo principal, en bytes. El IDE admite hasta 65536.", [],
            IdeTab.Compiling, "General", "Stack Size:",
            guidance: "Subilo si ves GPF en procedimientos con recursión o con muchas variables " +
                      "locales grandes (GROUPs, QUEUEs declaradas en el procedimiento). Es memoria " +
                      "reservada por hilo, así que en una aplicación con muchos hilos un valor muy " +
                      "alto se multiplica. Conviene que sea el mismo en todos los proyectos del " +
                      "multi-DLL: el stack es uno solo y lo fija el EXE.");

        Ide("CopyCore", "Copiar las DLL referenciadas", PropertyEditorKind.Boolean,
            "Copia a la carpeta de salida las DLL de las que depende el proyecto.", BoolChoices,
            IdeTab.Compiling, "General", "Copy Referenced Dlls to output",
            guidance: "Cómodo en desarrollo: deja todo junto y listo para correr. En un build de " +
                      "distribución suele preferirse apagado, para que el instalador controle qué " +
                      "DLL se entregan y en qué versión, en vez de arrastrar lo que haya quedado " +
                      "en la carpeta de salida.");

        // ---- Pestaña Compiling · Output ---------------------------------------------------
        Ide("vid", "Información de depuración", PropertyEditorKind.Choice,
            "Información de variables para el debugger de Clarion.", ["full", "min", "off"],
            IdeTab.Compiling, "Output", "Debug Info:",
            guidance: "full es lo que permite inspeccionar variables en el debugger; es lo normal " +
                      "en Debug. En Release se usa off: agrega peso al binario y expone nombres de " +
                      "variables y estructuras internas. Si un proyecto del multi-DLL quedó en full " +
                      "para Release, casi siempre es resto de una sesión de depuración que nadie " +
                      "revirtió.");

        Ide("warnings", "Warnings del compilador", PropertyEditorKind.Choice,
            "Habilita la emisión de warnings del compilador.", ["on", "off"],
            IdeTab.Compiling, "Output", "Warning Level:",
            guidance: "Dejalo en on. No cambia el binario ni el tiempo de ejecución, sólo te avisa " +
                      "de cosas que el compilador acepta pero probablemente no quisiste escribir. " +
                      "Apagarlo no arregla nada, sólo deja de contarte.");

        Ide("GenerateMap", "Generar archivo .map", PropertyEditorKind.Boolean,
            "Genera el archivo de mapa del linker, que es lo que permite ubicar la dirección " +
            "de un GPF en el código.", BoolChoices,
            IdeTab.Compiling, "Output", "Generate MAP",
            guidance: "Conviene tenerlo en True también en Release. El .map es un archivo aparte: " +
                      "no se distribuye con el ejecutable ni le agrega peso, y no cuesta nada en " +
                      "tiempo de ejecución. Sin él, un GPF reportado por un cliente es una dirección " +
                      "de memoria sin nombre y no hay forma de saber de qué procedimiento salió. " +
                      "Guardá el .map junto con la versión que entregaste: sirve sólo para ese build.");

        Ide("line_numbers", "Números de línea en el .map", PropertyEditorKind.Boolean,
            "Agrega información de números de línea AL ARCHIVO .MAP, no al ejecutable. Sin " +
            "GenerateMap no hace nada: el IDE deshabilita este control cuando Generate MAP está apagado.",
            BoolChoices,
            IdeTab.Compiling, "Output", "Add Line Number information to map", dependsOn: "GenerateMap",
            guidance: "Es el complemento de Generate MAP: sin esto el .map te da el procedimiento, " +
                      "con esto te da además la línea. Agranda el .map, que no se distribuye, así " +
                      "que el costo es sólo de disco. Ojo: si Generate MAP está apagado, esto no " +
                      "hace absolutamente nada — el IDE directamente deshabilita el casillero.");

        // ---- Pestaña Compiling · Runtime Checks: ------------------------------------------
        Ide("check_index", "Verificar índices de array", PropertyEditorKind.Boolean,
            "Chequea en tiempo de ejecución que los índices de array estén dentro de rango.", BoolChoices,
            IdeTab.Compiling, "Runtime Checks:", "Index out of range",
            guidance: "Prendido, cada acceso a un array se valida y el programa aborta con un error " +
                      "claro cuando el índice se va de rango. Apagado, ese mismo acceso lee o pisa " +
                      "memoria ajena en silencio, y el síntoma aparece después y en otro lado. " +
                      "La convención es True en Debug y False en Release por el costo en performance; " +
                      "si tu aplicación no es sensible a eso, dejarlo prendido en Release convierte " +
                      "corrupción silenciosa en un error que se puede diagnosticar.");

        Ide("check_stack", "Verificar desborde de stack", PropertyEditorKind.Boolean,
            "Chequea en tiempo de ejecución el uso del stack.", BoolChoices,
            IdeTab.Compiling, "Runtime Checks:", "Stack Overflow",
            guidance: "Mismo compromiso que el chequeo de índices: detecta el desborde en el momento " +
                      "en que pasa, en vez de dejar que corrompa memoria. True en Debug y False en " +
                      "Release es lo habitual. Si lo tenés que prender en Release para cazar un bug, " +
                      "acordate de apagarlo después — es de las cosas que quedan prendidas sin que " +
                      "nadie se dé cuenta.");

        // ---- Pestaña Debug ----------------------------------------------------------------
        Ide("StartAction", "Qué arranca al depurar", PropertyEditorKind.Choice,
            "Si al depurar arranca este proyecto, un programa externo o el navegador.",
            ["Project", "Program", "StartURL"],
            IdeTab.Debug, "Start Action", "Start Project / Start External / Start Browser in URL:");

        Ide("StartProgram", "Programa externo", PropertyEditorKind.Path,
            "Ejecutable a lanzar cuando Start Action es un programa externo.", [],
            IdeTab.Debug, "Start Action", "Start External");

        Ide("StartURL", "URL", PropertyEditorKind.Text,
            "Dirección a abrir cuando Start Action es el navegador.", [],
            IdeTab.Debug, "Start Action", "Start Browser in URL:");

        Ide("StartArguments", "Argumentos de línea de comandos", PropertyEditorKind.Text,
            "Argumentos que recibe el programa al depurarlo.", [],
            IdeTab.Debug, "Start Options", "Command line");

        Ide("StartWorkingDirectory", "Directorio de trabajo", PropertyEditorKind.Path,
            "Carpeta desde la que se ejecuta el programa al depurarlo.", [],
            IdeTab.Debug, "Start Options", "Working Directory:");

        // ---- Pestaña Build Events ---------------------------------------------------------
        Ide("PreBuildEvent", "Comando pre-build", PropertyEditorKind.Text,
            "Línea de comandos que se ejecuta antes de compilar.", [],
            IdeTab.BuildEvents, "Build Events", "Pre-build event command line:");

        Ide("PostBuildEvent", "Comando post-build", PropertyEditorKind.Text,
            "Línea de comandos que se ejecuta después de compilar.", [],
            IdeTab.BuildEvents, "Build Events", "Post-build event command line:");

        Ide("RunPostBuildEvent", "Cuándo correr el post-build", PropertyEditorKind.Choice,
            "Condición bajo la cual se ejecuta el comando post-build.",
            ["Always", "OnBuildSuccess", "OnOutputUpdated"],
            IdeTab.BuildEvents, "Build Events", "Run the post-build event:");

        // ---- Sin presencia en el diálogo del IDE ------------------------------------------
        // Están en el .cwproj pero el diálogo de propiedades no las muestra en ninguna pestaña.
        Add("DebugSymbols", "Símbolos de depuración (MSBuild)", PropertyEditorKind.Boolean,
            "Propiedad genérica de MSBuild. El IDE la escribe pero no la expone, y el compilador " +
            "de Clarion no la lee: quien controla la info de depuración es Debug Info (vid).", BoolChoices);

        Add("DebugType", "Tipo de símbolos (MSBuild)", PropertyEditorKind.Choice,
            "Propiedad genérica de MSBuild. El IDE la escribe pero no la expone, y el compilador " +
            "de Clarion no la lee.", ["Full", "None", "PdbOnly"]);

        Add("dep", "DEP (Data Execution Prevention)", PropertyEditorKind.Boolean,
            "Marca el binario como compatible con DEP. No aparece en el diálogo de Clarion 11 " +
            "y sus targets no la leen; es de Clarion 12.", BoolChoices);

        Add("dynamic_base", "ASLR (dynamic base)", PropertyEditorKind.Boolean,
            "Marca el binario como reubicable. No aparece en el diálogo de Clarion 11 y sus " +
            "targets no la leen; es de Clarion 12.", BoolChoices);

        Add("check_case", "Verificar CASE en runtime", PropertyEditorKind.Boolean,
            "Chequea estructuras CASE sin rama coincidente en tiempo de ejecución.", BoolChoices);

        Add("IntermediateOutputPath", "Carpeta de intermedios", PropertyEditorKind.Path,
            "Carpeta de objetos intermedios (.obj).", []);

        Add("compress", "Comprimir binario", PropertyEditorKind.Boolean,
            "Comprime el ejecutable resultante.", BoolChoices);

        Add("keep_asm", "Conservar assembler", PropertyEditorKind.Boolean,
            "Deja los listados de assembler generados.", BoolChoices);

        Add("profile", "Habilitar profiling", PropertyEditorKind.Boolean,
            "Genera información para el profiler.", BoolChoices);

        Add("verbose", "Compilación verbose", PropertyEditorKind.Boolean,
            "Salida detallada del compilador.", BoolChoices);

        Add("PragmaOptions", "Opciones pragma", PropertyEditorKind.Text,
            "Opciones adicionales pasadas al compilador vía pragma.", []);

        Add("LinkerOptions", "Opciones del linker", PropertyEditorKind.Text,
            "Opciones adicionales pasadas al linker.", []);

        Add("Optimize", "Optimizar", PropertyEditorKind.Boolean,
            "Habilita optimizaciones del compilador.", BoolChoices);

        static void Add(string name, string label, PropertyEditorKind kind, string description,
                        IReadOnlyList<string> choices) =>
            Known[name] = new PropertyInfo(name, label, kind, description, choices);

        static void Ide(string name, string label, PropertyEditorKind kind, string description,
                        IReadOnlyList<string> choices, IdeTab tab, string? group, string ideLabel,
                        string? dependsOn = null, string? guidance = null) =>
            Known[name] = new PropertyInfo(name, label, kind, description, choices)
            {
                Tab = tab,
                IdeGroup = group,
                IdeLabel = ideLabel,
                IdeOrder = ++_orden,
                DependsOn = dependsOn,
                Guidance = guidance,
            };
    }

    public static bool IsNeverUnify(string name) => NeverUnify.Contains(name);

    public static PropertyInfo Describe(string name) =>
        Known.TryGetValue(name, out var info) ? info : PropertyInfo.Unknown(name);

    public static bool IsKnown(string name) => Known.ContainsKey(name);

    public static IEnumerable<PropertyInfo> AllKnown =>
        Known.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Las propiedades que el IDE sí expone, en el orden en que aparecen en el diálogo.</summary>
    public static IEnumerable<PropertyInfo> InIdeOrder =>
        Known.Values.Where(p => p.Tab != IdeTab.None).OrderBy(p => p.IdeOrder);
}
