using System.Xml.Linq;
using SDProjectEdit.Core.Analysis;
using SDProjectEdit.Core.Io;
using SDProjectEdit.Core.Model;

namespace SDProjectEdit.Core.Planning;

public enum ConsolidationAction
{
    /// <summary>El .cwproj ya declara ese valor y nada lo pisa. No se toca.</summary>
    YaEstaBien,

    /// <summary>El .cwproj declara un valor pero el Common.props lo pisaba. Se escribe el que de verdad regía.</summary>
    Corregir,

    /// <summary>El valor venía sólo del Common.props. Se escribe en el .cwproj.</summary>
    Absorber,
}

public sealed record ConsolidationChange(
    string Project,
    PropertyKey Key,
    string? EnArchivo,
    string Efectivo,
    ConsolidationAction Accion);

public sealed class ConsolidationOptions
{
    public bool CreateBackup { get; init; } = true;
    public string CommonPropsFileName { get; init; } = "Common.props";

    /// <summary>Mover el PropertyGroup general al principio, como lo espera el IDE de Clarion.</summary>
    public bool ReordenarGeneralAlPrincipio { get; init; } = true;
}

/// <summary>
/// Absorbe un Common.props importado: escribe en cada .cwproj los valores que de verdad regían,
/// saca el Import y borra el archivo común.
///
/// El punto delicado es la precedencia. En MSBuild gana el último asignado en orden de documento,
/// así que un PropertyGroup que quedó ANTES del Import lo pisa el común, y uno que quedó DESPUÉS
/// gana sobre el común. Dentro de un mismo .cwproj pueden darse las dos cosas a la vez. Por eso no
/// se puede asumir una precedencia fija: hay que recorrer cada archivo en orden.
///
/// La consolidación preserva el COMPORTAMIENTO, no el texto: lo que compilaba con un valor sigue
/// compilando con ese valor, aunque el archivo dijera otra cosa. Cambiar valores es trabajo de 'set'.
/// </summary>
public sealed class ConsolidationPlan
{
    private ConsolidationPlan(
        SolutionSet solution,
        ConsolidationOptions options,
        string commonPropsPath,
        IReadOnlyList<ClarionProjectFile> afectados,
        IReadOnlyList<ConsolidationChange> changes,
        IReadOnlyDictionary<string, Dictionary<PropertyKey, string>> efectivos,
        IReadOnlyList<string> blockers)
    {
        Solution = solution;
        Options = options;
        CommonPropsPath = commonPropsPath;
        Afectados = afectados;
        Changes = changes;
        Efectivos = efectivos;
        Blockers = blockers;
    }

    public SolutionSet Solution { get; }
    public ConsolidationOptions Options { get; }
    public string CommonPropsPath { get; }

    /// <summary>Los proyectos que importan el Common.props.</summary>
    public IReadOnlyList<ClarionProjectFile> Afectados { get; }

    public IReadOnlyList<ConsolidationChange> Changes { get; }

    /// <summary>Valor efectivo por proyecto, calculado antes de tocar nada. Es la referencia a preservar.</summary>
    public IReadOnlyDictionary<string, Dictionary<PropertyKey, string>> Efectivos { get; }

    public IReadOnlyList<string> Blockers { get; }

    public bool CanApply => Blockers.Count == 0 && Afectados.Count > 0;

    /// <summary>Los casos en que el archivo decía una cosa y regía otra. Drift silencioso.</summary>
    public IEnumerable<ConsolidationChange> Pisados =>
        Changes.Where(c => c.Accion == ConsolidationAction.Corregir);

    public static ConsolidationPlan Create(SolutionSet solution, ConsolidationOptions options)
    {
        var blockers = new List<string>();
        var commonPath = Path.Combine(solution.RootDirectory, options.CommonPropsFileName);

        var afectados = solution.Projects
            .Where(p => p.FindCommonPropsImport(options.CommonPropsFileName) is not null)
            .ToList();

        if (afectados.Count == 0)
            return new ConsolidationPlan(solution, options, commonPath, [], [], new Dictionary<string, Dictionary<PropertyKey, string>>(),
                [$"Ningún .cwproj importa {options.CommonPropsFileName}: no hay nada que consolidar."]);

        if (!File.Exists(commonPath))
        {
            blockers.Add(
                $"{afectados.Count} proyecto(s) importan {options.CommonPropsFileName} pero el archivo no existe en {solution.RootDirectory}. " +
                "Tal como está, MSBuild falla con MSB4019 y esos proyectos no compilan. Restaurá el archivo y volvé a correr esto, " +
                "o sacá el Import a mano de cada .cwproj.");
            return new ConsolidationPlan(solution, options, commonPath, afectados, [], new Dictionary<string, Dictionary<PropertyKey, string>>(), blockers);
        }

        ClarionProjectFile common;
        try { common = ClarionProjectFile.Load(commonPath); }
        catch (Exception ex)
        {
            blockers.Add($"No se pudo leer {options.CommonPropsFileName}: {ex.Message}");
            return new ConsolidationPlan(solution, options, commonPath, afectados, [], new Dictionary<string, Dictionary<PropertyKey, string>>(), blockers);
        }

        foreach (var error in solution.LoadErrors) blockers.Add($"No se pudo leer un proyecto — {error}");

        var changes = new List<ConsolidationChange>();
        var efectivos = new Dictionary<string, Dictionary<PropertyKey, string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in afectados)
        {
            var efectivo = Evaluar(project, common, options.CommonPropsFileName);
            efectivos[project.Name] = efectivo;

            foreach (var (key, valor) in efectivo.OrderBy(kv => kv.Key))
            {
                if (PropertyCatalog.IsNeverUnify(key.Name) && project.Find(key) is not null)
                    continue; // vive en el proyecto y nadie la pisa; no se toca

                var enArchivo = project.Find(key)?.Value;
                var accion = enArchivo is null
                    ? ConsolidationAction.Absorber
                    : string.Equals(enArchivo, valor, StringComparison.Ordinal)
                        ? ConsolidationAction.YaEstaBien
                        : ConsolidationAction.Corregir;

                changes.Add(new ConsolidationChange(project.Name, key, enArchivo, valor, accion));
            }

            foreach (var grupo in project.UnrecognizedGroups)
                blockers.Add($"{project.FileName}: tiene un PropertyGroup con Condition que no se entiende " +
                             $"({grupo.RawCondition?.Trim()}). No se puede consolidar sin riesgo de cambiar el comportamiento.");
        }

        return new ConsolidationPlan(solution, options, commonPath, afectados, changes, efectivos, blockers);
    }

    /// <summary>
    /// Recorre el .cwproj en orden de documento aplicando cada PropertyGroup, y al llegar al Import
    /// aplica los del archivo común. Lo último que asigna, gana: es lo que hace MSBuild.
    /// </summary>
    public static Dictionary<PropertyKey, string> Evaluar(
        ClarionProjectFile project, ClarionProjectFile common, string commonPropsFileName)
    {
        var efectivo = new Dictionary<PropertyKey, string>();
        var ns = (XNamespace)ClarionProjectFile.MsBuildNamespace;

        foreach (var elemento in project.Document.Root!.Elements())
        {
            if (elemento.Name == ns + "PropertyGroup")
            {
                var grupo = project.PropertyGroups.FirstOrDefault(g => ReferenceEquals(g.Element, elemento));
                if (grupo is null || !grupo.ScopeRecognized) continue;
                Aplicar(efectivo, grupo.Scope, elemento);
            }
            else if (elemento.Name == ns + "Import")
            {
                var destino = (string?)elemento.Attribute("Project") ?? "";
                if (!destino.EndsWith(commonPropsFileName, StringComparison.OrdinalIgnoreCase)) continue;

                foreach (var grupoComun in common.PropertyGroups.Where(g => g.ScopeRecognized))
                    Aplicar(efectivo, grupoComun.Scope, grupoComun.Element);
            }
        }

        return efectivo;

        static void Aplicar(Dictionary<PropertyKey, string> efectivo, PropertyScope scope, XElement grupo)
        {
            foreach (var prop in grupo.Elements())
            {
                // Una propiedad con Condition propia no se puede resolver estáticamente; se deja como está.
                if (prop.Attribute("Condition") is not null) continue;
                efectivo[new PropertyKey(scope, prop.Name.LocalName)] = prop.Value;
            }
        }
    }
}
