using SDProjectEdit.Core.Analysis;
using SDProjectEdit.Core.Io;
using SDProjectEdit.Core.Model;
using SDProjectEdit.Core.Planning;
using SDProjectEdit.Core.Reporting;

namespace SDProjectEdit.App.Cli;

internal static class CommandLine
{
    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitVerificationFailed = 2;
    public const int ExitBadUsage = 3;

    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "analizar", "analyze", "plan", "aplicar", "apply", "verificar", "verify", "set",
        "propiedades", "properties", "consolidar", "consolidate",
        "-h", "--help", "help", "/?", "ayuda", "--version",
    };

    /// <summary>True si el token es un comando de la CLI (y no, por ejemplo, un path suelto).</summary>
    public static bool IsCommand(string token) => Commands.Contains(token);

    /// <summary>
    /// Frena si el IDE de Clarion está abierto: reescribe los .cwproj desde su copia en memoria
    /// y se llevaría puesto lo que escribamos.
    /// </summary>
    private static bool IdeAbierto(CliOptions options)
    {
        var abiertos = ClarionIde.Abiertos();
        if (abiertos.Count == 0) return false;

        if (options.Force)
        {
            Console.WriteLine($"aviso: {ClarionIde.Advertencia(abiertos).Split('\n')[0]} Se sigue igual por --force.");
            return false;
        }

        Console.Error.WriteLine("ERROR: " + ClarionIde.Advertencia(abiertos));
        return true;
    }

    public static int Run(string[] args)
    {
        try
        {
            return Dispatch(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            return ExitError;
        }
    }

    private static int Dispatch(string[] args)
    {
        var command = args[0].ToLowerInvariant();
        if (command is "-h" or "--help" or "help" or "/?" or "ayuda") { PrintUsage(); return ExitOk; }
        // Se lee del ensamblado, no de un literal: un número a mano se desincroniza del tag
        // y termina publicándose una release que dice otra versión.
        if (command is "--version")
        {
            var version = typeof(CommandLine).Assembly.GetName().Version;
            Console.WriteLine($"SDProjectEdit {version?.ToString(3) ?? "(versión desconocida)"}");
            return ExitOk;
        }

        // No necesita un solution: es la tabla de equivalencias con el diálogo del IDE.
        if (command is "propiedades" or "properties") { Console.WriteLine(TextReport.Catalog()); return ExitOk; }

        var options = CliOptions.Parse(args, out var error);
        if (error is not null) { Console.Error.WriteLine($"ERROR: {error}"); PrintUsage(); return ExitBadUsage; }
        if (options.Path is null) { Console.Error.WriteLine("ERROR: falta el path del solution."); return ExitBadUsage; }

        return command switch
        {
            "analizar" or "analyze" => Analyze(options),
            "set" => Set(options),
            "consolidar" or "consolidate" => Consolidate(options),

            // El flujo de Common.props + Import quedó descartado: el IDE de Clarion borra el
            // Import cada vez que se guarda el diálogo de propiedades de un proyecto, y ese
            // proyecto queda desincronizado del resto sin aviso.
            "plan" or "aplicar" or "apply" or "verificar" or "verify" => Retirado(command),

            _ => Unknown(command),
        };

        static int Retirado(string command)
        {
            Console.Error.WriteLine($"ERROR: '{command}' ya no existe.");
            Console.Error.WriteLine();
            Console.Error.WriteLine("Centralizar la configuración en un Common.props importado no funciona con Clarion:");
            Console.Error.WriteLine("el IDE descarta el Import cada vez que guardás el diálogo de propiedades de un");
            Console.Error.WriteLine("proyecto, y ese proyecto deja de recibir la configuración común sin avisar.");
            Console.Error.WriteLine();
            Console.Error.WriteLine("Ahora los valores se escriben literalmente en cada .cwproj:");
            Console.Error.WriteLine("  SDProjectEdit analizar <path>                      ver qué difiere entre proyectos");
            Console.Error.WriteLine("  SDProjectEdit set <path> Release:GenerateMap=True  escribirlo en todos");
            return ExitBadUsage;
        }

        static int Unknown(string command)
        {
            Console.Error.WriteLine($"ERROR: comando desconocido '{command}'.");
            PrintUsage();
            return ExitBadUsage;
        }
    }

    // ---- comandos ------------------------------------------------------------------------

    private static int Analyze(CliOptions options)
    {
        var matrix = LoadMatrix(options);
        Console.WriteLine(TextReport.Survey(matrix));
        Console.WriteLine(TextReport.Divergences(matrix));
        return matrix.Solution.LoadErrors.Count > 0 ? ExitError : ExitOk;
    }

    /// <summary>
    /// Absorbe un Common.props importado: escribe en cada .cwproj los valores que de verdad regían,
    /// saca el Import y borra el archivo común. Preserva el comportamiento, no el texto.
    /// </summary>
    private static int Consolidate(CliOptions options)
    {
        var solution = SolutionSet.Load(options.Path!, !options.IncludeOrphans, options.Recursive);
        if (solution.Projects.Count == 0)
        {
            Console.Error.WriteLine($"ERROR: no se encontró ningún .cwproj en '{solution.RootDirectory}'.");
            return ExitError;
        }

        var plan = ConsolidationPlan.Create(solution, new ConsolidationOptions { CreateBackup = !options.NoBackup });
        Console.WriteLine(TextReport.Consolidation(plan));

        // Que no haya nada que consolidar no es un error: es el estado deseado.
        if (plan.Afectados.Count == 0) return ExitOk;
        if (!plan.CanApply) return ExitError;

        var simulacion = ConsolidationExecutor.Apply(plan, dryRun: true);
        if (simulacion.Errors.Count > 0)
        {
            Console.Error.WriteLine("No se escribió ningún archivo:");
            foreach (var e in simulacion.Errors) Console.Error.WriteLine($"  {e}");
            return ExitError;
        }

        if (options.DryRun)
        {
            Console.WriteLine($"Simulación: se habrían reescrito {simulacion.Changes.Count} archivo(s) " +
                              $"y borrado {Path.GetFileName(plan.CommonPropsPath)}.");
            return ExitOk;
        }

        if (IdeAbierto(options)) return ExitError;

        if (!options.AssumeYes)
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Se requiere confirmación. Volvé a correrlo con --yes.");
                return ExitError;
            }
            Console.Write($"\n¿Consolidar {simulacion.Changes.Count} .cwproj y borrar {Path.GetFileName(plan.CommonPropsPath)}? [s/N] ");
            var respuesta = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(respuesta) || !respuesta.StartsWith('s') && !respuesta.StartsWith('S'))
            {
                Console.WriteLine("Cancelado. No se escribió nada.");
                return ExitOk;
            }
        }

        var resultado = ConsolidationExecutor.Apply(plan, dryRun: false);
        if (!resultado.Applied)
        {
            Console.Error.WriteLine("No se escribió ningún archivo:");
            foreach (var e in resultado.Errors) Console.Error.WriteLine($"  {e}");
            return ExitError;
        }

        Console.WriteLine($"{resultado.Changes.Count} archivo(s) consolidados, y {Path.GetFileName(plan.CommonPropsPath)} borrado.");
        if (resultado.BackupDirectory is not null) Console.WriteLine($"Backup: {resultado.BackupDirectory}");
        foreach (var c in resultado.Changes) Console.WriteLine($"  {c.FileName}");
        Console.WriteLine("\nCorré un Rebuild Solution completo para validar.");
        return ExitOk;
    }

    /// <summary>
    /// Escribe uno o más valores en TODOS los .cwproj del solution. Sin Common.props: los valores
    /// van literales en cada archivo, que es lo único que el IDE de Clarion respeta al guardar.
    /// </summary>
    private static int Set(CliOptions options)
    {
        if (options.Assignments.Count == 0)
        {
            Console.Error.WriteLine("ERROR: 'set' necesita al menos un Ambito:Propiedad=Valor.");
            Console.Error.WriteLine("Por ejemplo: SDProjectEdit set X:\\MiSolution Release:GenerateMap=True");
            return ExitBadUsage;
        }

        var solution = SolutionSet.Load(options.Path!, !options.IncludeOrphans, options.Recursive);
        if (solution.Projects.Count == 0)
        {
            Console.Error.WriteLine($"ERROR: no se encontró ningún .cwproj en '{solution.RootDirectory}'.");
            return ExitError;
        }

        foreach (var warning in solution.Warnings) Console.WriteLine($"aviso: {warning.Message}");

        var plan = BulkEditPlan.Create(
            solution,
            [.. options.Assignments.Select(a => new Assignment(a.Key, a.Value))],
            new BulkEditOptions { CreateBackup = !options.NoBackup, Exclude = options.Exclude });

        Console.WriteLine(TextReport.BulkEdit(plan));
        if (!plan.CanApply) return ExitError;
        if (!plan.Effective.Any()) return ExitOk;

        var simulacion = BulkEditExecutor.Apply(plan, dryRun: true);
        if (simulacion.Errors.Count > 0)
        {
            Console.Error.WriteLine("No se escribió ningún archivo:");
            foreach (var e in simulacion.Errors) Console.Error.WriteLine($"  {e}");
            return ExitError;
        }

        if (options.DryRun)
        {
            Console.WriteLine($"Simulación: se habrían escrito {simulacion.Changes.Count} archivo(s).");
            return ExitOk;
        }

        if (IdeAbierto(options)) return ExitError;

        if (!options.AssumeYes)
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Se requiere confirmación. Volvé a correrlo con --yes.");
                return ExitError;
            }
            Console.Write($"\n¿Escribir los cambios en {simulacion.Changes.Count} .cwproj? [s/N] ");
            var respuesta = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(respuesta) || !respuesta.StartsWith('s') && !respuesta.StartsWith('S'))
            {
                Console.WriteLine("Cancelado. No se escribió nada.");
                return ExitOk;
            }
        }

        var resultado = BulkEditExecutor.Apply(plan, dryRun: false);
        if (!resultado.Applied)
        {
            Console.Error.WriteLine("No se escribió ningún archivo:");
            foreach (var e in resultado.Errors) Console.Error.WriteLine($"  {e}");
            return ExitError;
        }

        Console.WriteLine($"{resultado.Changes.Count} archivo(s) escritos.");
        if (resultado.BackupDirectory is not null) Console.WriteLine($"Backup: {resultado.BackupDirectory}");
        foreach (var c in resultado.Changes) Console.WriteLine($"  {c.FileName}");
        Console.WriteLine("\nCorré un Rebuild Solution completo para validar.");
        return ExitOk;
    }

    // ---- helpers -------------------------------------------------------------------------

    private static PropertyMatrix LoadMatrix(CliOptions options)
    {
        var solution = SolutionSet.Load(options.Path!, !options.IncludeOrphans, options.Recursive);
        if (solution.Projects.Count == 0)
            throw new InvalidOperationException($"No se encontró ningún .cwproj en '{solution.RootDirectory}'.");
        return PropertyMatrix.Build(solution);
    }

    private static void PrintUsage() => Console.WriteLine("""
        SDProjectEdit — Editor de proyectos multi-DLL de Clarion

        Uso:
          SDProjectEdit                                   Abre la ventana.
          SDProjectEdit gui [<path>]                      Abre la ventana con ese solution cargado.
          SDProjectEdit <comando> <path> [opciones]

        <path> puede ser la carpeta del solution, un .sln o un .cwproj suelto.

        Comandos
          analizar    Relevamiento de todos los .cwproj, agrupado igual que el diálogo de
                      propiedades del IDE, y detección de divergencias. No escribe nada.
          set         Escribe uno o más valores en TODOS los .cwproj del solution.
          consolidar  Absorbe un Common.props heredado: escribe en cada .cwproj los valores que
                      de verdad regían, saca el Import y borra el archivo común. No cambia el
                      comportamiento — lo verifica archivo por archivo antes de escribir.
          propiedades Tabla de equivalencias entre los nombres MSBuild del .cwproj y las
                      etiquetas del diálogo de propiedades del IDE de Clarion. No lleva <path>.

        Los valores van literales en cada .cwproj. No se usa Common.props ni Import: el IDE de
        Clarion los descarta al guardar el diálogo de propiedades de un proyecto, y ese proyecto
        queda desincronizado del resto sin que nada lo avise.

        Asignaciones de 'set' (Ambito es 'general' o el nombre de la Configuration)
          Ambito:Propiedad=Valor    Por ejemplo Release:GenerateMap=True o general:stack_size=32768.
                                    Si la propiedad no está en un proyecto, se agrega; si el
                                    PropertyGroup de ese ámbito no existe, se crea.

        Otras opciones
          --excepto P1,P2           Proyectos que quedan afuera, por nombre.
          --yes                     No pedir confirmación.
          --dry-run                 Muestra qué cambiaría sin escribir nada.
          --all                     Incluye .cwproj que están en disco pero no en el .sln.
          --recursive               Busca .cwproj también en subcarpetas.
          --no-backup               No copiar los originales a .sdprojectedit\backup\.

        Códigos de salida: 0 ok · 1 error · 2 verificación fallida · 3 uso incorrecto

        Ejemplos
          SDProjectEdit analizar X:\MiSolution
          SDProjectEdit propiedades
          SDProjectEdit set X:\MiSolution Release:GenerateMap=True --dry-run
          SDProjectEdit set X:\MiSolution Release:GenerateMap=True Release:line_numbers=True --yes
          SDProjectEdit set X:\MiSolution Release:vid=off --excepto SDGI0 --yes
        """);
}
