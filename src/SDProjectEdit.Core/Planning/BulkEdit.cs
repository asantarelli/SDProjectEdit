using System.Xml.Linq;
using SDProjectEdit.Core.Analysis;
using SDProjectEdit.Core.Io;
using SDProjectEdit.Core.Model;

namespace SDProjectEdit.Core.Planning;

/// <summary>Una asignación: en este ámbito, esta propiedad pasa a valer esto, en todos los proyectos.</summary>
public sealed record Assignment(PropertyKey Key, string Value);

public enum ChangeAction
{
    /// <summary>El proyecto ya tenía ese valor. No se toca.</summary>
    Unchanged,

    /// <summary>La propiedad existe con otro valor y se reemplaza.</summary>
    Updated,

    /// <summary>La propiedad no existía en ese ámbito y se agrega.</summary>
    Added,

    /// <summary>No se toca: proyecto excluido, o la propiedad no es editable automáticamente.</summary>
    Skipped,
}

public sealed record PropertyChange(
    string Project,
    PropertyKey Key,
    string? Before,
    string After,
    ChangeAction Action,
    string? Reason = null)
{
    public string BeforeText => Before ?? "(no estaba)";
}

public sealed class BulkEditOptions
{
    public bool CreateBackup { get; init; } = true;

    /// <summary>Proyectos que quedan afuera, por nombre (sin extensión).</summary>
    public IReadOnlySet<string> Exclude { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Edición en masa: escribe los valores literalmente en cada .cwproj.
///
/// No usa Common.props ni Import. El IDE de Clarion reescribe el .cwproj cada vez que se guarda
/// el diálogo de propiedades de un proyecto, y al hacerlo descarta cualquier Import que no
/// conozca — con lo que ese proyecto queda desincronizado del resto sin que nada lo avise.
/// Valores literales en cada archivo es lo único que el IDE respeta.
/// </summary>
public sealed class BulkEditPlan
{
    private BulkEditPlan(
        SolutionSet solution,
        IReadOnlyList<Assignment> assignments,
        BulkEditOptions options,
        IReadOnlyList<PropertyChange> changes,
        IReadOnlyList<string> blockers)
    {
        Solution = solution;
        Assignments = assignments;
        Options = options;
        Changes = changes;
        Blockers = blockers;
    }

    public SolutionSet Solution { get; }
    public IReadOnlyList<Assignment> Assignments { get; }
    public BulkEditOptions Options { get; }
    public IReadOnlyList<PropertyChange> Changes { get; }
    public IReadOnlyList<string> Blockers { get; }

    public bool CanApply => Blockers.Count == 0;

    public IEnumerable<PropertyChange> Effective =>
        Changes.Where(c => c.Action is ChangeAction.Updated or ChangeAction.Added);

    public IEnumerable<string> TouchedProjects =>
        Effective.Select(c => c.Project).Distinct(StringComparer.OrdinalIgnoreCase);

    public static BulkEditPlan Create(
        SolutionSet solution,
        IReadOnlyList<Assignment> assignments,
        BulkEditOptions options)
    {
        var blockers = new List<string>();
        var changes = new List<PropertyChange>();

        foreach (var a in assignments)
        {
            if (PropertyCatalog.IsNeverUnify(a.Key.Name))
                blockers.Add($"{a.Key.Name}: es una propiedad por-proyecto (identifica al proyecto o define qué linkea). No se edita en masa.");
        }

        foreach (var error in solution.LoadErrors)
            blockers.Add($"No se pudo leer un proyecto — {error}");

        // Con un Common.props en juego, el valor que escribamos puede quedar pisado según dónde
        // caiga el Import, y la herramienta reportaría un valor que no es el que rige. Antes de
        // editar hay que sacar esa indirección: para eso está 'consolidar'.
        var conImport = solution.Projects
            .Where(p => p.FindCommonPropsImport("Common.props") is not null)
            .Select(p => p.Name)
            .ToList();
        if (conImport.Count > 0)
            blockers.Add(
                $"{conImport.Count} proyecto(s) todavía importan Common.props: {string.Join(", ", conImport)}. " +
                "Según dónde quede el Import, lo que escribamos puede quedar pisado por el archivo común " +
                "y el valor efectivo sería otro que el del archivo. Corré primero 'consolidar' para absorberlo.");

        if (blockers.Count > 0)
            return new BulkEditPlan(solution, assignments, options, changes, blockers);

        foreach (var project in solution.Projects)
        {
            var excluido = options.Exclude.Contains(project.Name);

            foreach (var a in assignments)
            {
                var ocurrencia = project.Find(a.Key);

                if (excluido)
                {
                    changes.Add(new PropertyChange(project.Name, a.Key, ocurrencia?.Value, a.Value,
                        ChangeAction.Skipped, "proyecto excluido"));
                    continue;
                }

                if (ocurrencia is null)
                {
                    changes.Add(new PropertyChange(project.Name, a.Key, null, a.Value, ChangeAction.Added));
                    continue;
                }

                if (string.Equals(ocurrencia.Value, a.Value, StringComparison.Ordinal))
                {
                    changes.Add(new PropertyChange(project.Name, a.Key, ocurrencia.Value, a.Value, ChangeAction.Unchanged));
                    continue;
                }

                if (!ocurrencia.IsSafeToRemove)
                {
                    var motivo = !string.IsNullOrEmpty(ocurrencia.OwnCondition)
                        ? $"la declara con Condition propia ({ocurrencia.OwnCondition.Trim()})"
                        : $"la declara repartida en varias líneas (línea {ocurrencia.LineIndex + 1})";
                    changes.Add(new PropertyChange(project.Name, a.Key, ocurrencia.Value, a.Value,
                        ChangeAction.Skipped, motivo));
                    continue;
                }

                changes.Add(new PropertyChange(project.Name, a.Key, ocurrencia.Value, a.Value, ChangeAction.Updated));
            }
        }

        return new BulkEditPlan(solution, assignments, options, changes, blockers);
    }
}

/// <summary>
/// Escribe el plan. Igual que el resto de la herramienta: todo se construye y valida en memoria,
/// y si un solo archivo no sobrevive la validación no se escribe ninguno.
/// </summary>
public static class BulkEditExecutor
{
    public static ApplyResult Apply(BulkEditPlan plan, bool dryRun)
    {
        var errors = new List<string>(plan.Blockers);
        if (errors.Count > 0) return ApplyResult.Failed(errors);

        var fileChanges = new List<FileChange>();

        foreach (var project in plan.Solution.Projects)
        {
            var delProyecto = plan.Effective
                .Where(c => string.Equals(c.Project, project.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (delProyecto.Count == 0) continue;

            var editor = project.CreateEditor();
            var insercionesPorGrupo = new Dictionary<int, List<string>>();
            var gruposACrear = new Dictionary<PropertyScope, List<string>>();

            foreach (var cambio in delProyecto)
            {
                var ocurrencia = project.Find(cambio.Key);

                if (cambio.Action == ChangeAction.Updated && ocurrencia is not null)
                {
                    var indent = editor.IndentOf(ocurrencia.LineIndex);
                    editor.ReplaceLine(ocurrencia.LineIndex, Element(indent, cambio.Key.Name, cambio.After));
                    continue;
                }

                // Hay que agregarla. Si el PropertyGroup del ámbito existe, va adentro; si no, se crea.
                var grupo = project.PropertyGroups.FirstOrDefault(g => g.ScopeRecognized && g.Scope.Equals(cambio.Key.Scope));
                if (grupo is not null && grupo.EndLineIndex >= 0)
                {
                    var indent = grupo.Element.Elements().Any()
                        ? editor.IndentOf(ClarionProjectFile.LineIndexOf(grupo.Element.Elements().First()))
                        : editor.IndentOf(grupo.StartLineIndex) + project.Format.Indent;

                    if (!insercionesPorGrupo.TryGetValue(grupo.EndLineIndex, out var lista))
                        insercionesPorGrupo[grupo.EndLineIndex] = lista = [];
                    lista.Add(Element(indent, cambio.Key.Name, cambio.After));
                }
                else
                {
                    if (!gruposACrear.TryGetValue(cambio.Key.Scope, out var lista))
                        gruposACrear[cambio.Key.Scope] = lista = [];
                    lista.Add(Element(project.Format.Indent + project.Format.Indent, cambio.Key.Name, cambio.After));
                }
            }

            foreach (var (endLine, lineas) in insercionesPorGrupo)
                editor.InsertBefore(endLine, [.. lineas]);

            if (gruposACrear.Count > 0)
            {
                var ultimo = project.PropertyGroups
                    .Where(g => g.EndLineIndex >= 0)
                    .Select(g => g.EndLineIndex)
                    .DefaultIfEmpty(-1)
                    .Max();

                if (ultimo < 0)
                {
                    errors.Add($"{project.FileName}: no se pudo ubicar dónde crear el PropertyGroup que falta.");
                    continue;
                }

                var nuevas = new List<string>();
                foreach (var (scope, props) in gruposACrear)
                {
                    nuevas.Add(scope.IsGeneral
                        ? $"{project.Format.Indent}<PropertyGroup>"
                        : $"{project.Format.Indent}<PropertyGroup Condition=\" '$(Configuration)' == '{scope.Configuration}' \">");
                    nuevas.AddRange(props);
                    nuevas.Add($"{project.Format.Indent}</PropertyGroup>");
                }
                editor.InsertBefore(ultimo + 1, [.. nuevas]);
            }

            var texto = editor.Build();
            if (!TryParse(texto, project.FileName, errors)) continue;
            if (!VerifyValues(texto, project.FileName, delProyecto, errors)) continue;

            fileChanges.Add(new FileChange(project.Path, project.FileName, texto));
        }

        if (errors.Count > 0) return ApplyResult.Failed(errors);
        if (dryRun) return new ApplyResult { Applied = false, Changes = fileChanges, Errors = [] };

        string? backupDir = null;
        if (plan.Options.CreateBackup && fileChanges.Count > 0)
        {
            backupDir = Path.Combine(plan.Solution.RootDirectory, ".sdprojectedit", "backup",
                DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(backupDir);
            foreach (var c in fileChanges.Where(c => File.Exists(c.Path)))
                File.Copy(c.Path, Path.Combine(backupDir, c.FileName), overwrite: true);
        }

        foreach (var c in fileChanges)
        {
            var format = plan.Solution.Projects.First(p => p.Path == c.Path).Format;
            WriteText(c.Path, c.NewText, format);
        }

        return new ApplyResult { Applied = true, Changes = fileChanges, Errors = [], BackupDirectory = backupDir };
    }

    private static string Element(string indent, string name, string value) =>
        $"{indent}<{name}>{new XText(value)}</{name}>";

    private static bool TryParse(string text, string fileName, List<string> errors)
    {
        try { XDocument.Parse(text); return true; }
        catch (Exception ex)
        {
            errors.Add($"{fileName}: el resultado no es XML válido, se aborta sin escribir ({ex.Message}).");
            return false;
        }
    }

    /// <summary>Reparsea el resultado y confirma que cada propiedad quedó con el valor pedido.</summary>
    private static bool VerifyValues(string text, string fileName, List<PropertyChange> cambios, List<string> errors)
    {
        var doc = XDocument.Parse(text);
        var ns = (XNamespace)ClarionProjectFile.MsBuildNamespace;
        var ok = true;

        foreach (var cambio in cambios)
        {
            var scope = cambio.Key.Scope;
            var valores = doc.Root!
                .Elements(ns + "PropertyGroup")
                .Where(g =>
                {
                    var cond = (string?)g.Attribute("Condition") ?? "";
                    return scope.IsGeneral
                        ? cond.Length == 0
                        : cond.Contains($"'{scope.Configuration}'", StringComparison.OrdinalIgnoreCase);
                })
                .SelectMany(g => g.Elements())
                .Where(e => string.Equals(e.Name.LocalName, cambio.Key.Name, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value)
                .ToList();

            if (valores.Count != 1 || valores[0] != cambio.After)
            {
                errors.Add($"{fileName}: tras editar, <{cambio.Key.Name}> ({scope.Display}) quedó como " +
                           $"[{string.Join(", ", valores)}] en vez de '{cambio.After}'. Se aborta.");
                ok = false;
            }
        }
        return ok;
    }

    private static void WriteText(string path, string text, TextFileFormat format)
    {
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        if (format.Utf8Bom) stream.Write([0xEF, 0xBB, 0xBF]);
        stream.Write(bytes);
    }
}
