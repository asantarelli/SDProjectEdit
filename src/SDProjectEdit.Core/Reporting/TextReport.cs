using System.Text;
using SDProjectEdit.Core.Analysis;
using SDProjectEdit.Core.Planning;

namespace SDProjectEdit.Core.Reporting;

/// <summary>Render de texto plano de cada paso, compartido por la CLI y por los paneles de la GUI.</summary>
public static class TextReport
{
    public static string Survey(PropertyMatrix matrix)
    {
        var sb = new StringBuilder();
        var solution = matrix.Solution;
        var n = solution.Projects.Count;

        sb.AppendLine("RELEVAMIENTO");
        sb.AppendLine(new string('=', 78));
        sb.AppendLine($"Raíz          : {solution.RootDirectory}");
        sb.AppendLine($"Solution      : {(solution.SolutionPath is null ? "(ninguno)" : Path.GetFileName(solution.SolutionPath))}");
        sb.AppendLine($"Proyectos     : {n} — {string.Join(", ", matrix.ProjectNames)}");
        sb.AppendLine($"Configurations: {string.Join(", ", solution.Configurations)}");
        sb.AppendLine();

        foreach (var warning in solution.Warnings) sb.AppendLine($"  aviso: {warning.Message}");
        foreach (var error in solution.LoadErrors) sb.AppendLine($"  ERROR: {error}");
        if (solution.Warnings.Count > 0 || solution.LoadErrors.Count > 0) sb.AppendLine();

        // Agrupado como el diálogo de propiedades del IDE: primero la configuración (el combo
        // Configuration del diálogo), y adentro cada pestaña y recuadro en el orden en que
        // aparecen en pantalla. Lo que el IDE no muestra va al final, aparte.
        foreach (var scopeGroup in matrix.Rows
                     .GroupBy(r => r.Key.Scope)
                     .OrderBy(g => g.Key.IsGeneral ? 0 : 1)
                     .ThenBy(g => g.Key.Display, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"=== {scopeGroup.Key.Display} ===");

            foreach (var ideGroup in scopeGroup
                         .GroupBy(r => r.Info.IdePath)
                         .OrderBy(g => g.Min(r => r.Info.Tab == Model.IdeTab.None ? int.MaxValue : r.Info.IdeOrder)))
            {
                sb.AppendLine($"  [{ideGroup.Key}]");
                foreach (var row in ideGroup.OrderBy(r => r.Info.IdeOrder == 0 ? int.MaxValue : r.Info.IdeOrder)
                                            .ThenBy(r => r.Key.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var value = row.DistinctValues.Count == 1
                        ? Truncate(row.DistinctValues[0], 22)
                        : $"{row.DistinctValues.Count} valores distintos";
                    sb.AppendLine($"    {row.Info.DisplayLabel,-36} {row.Key.Name,-18} " +
                                  $"{row.StatusText,-21} {$"{row.PresentIn.Count}/{n}",-7} {value}");
                }
            }
            sb.AppendLine();
        }

        sb.AppendLine("Columnas: etiqueta en el IDE · nombre MSBuild · estado · en cuántos proyectos · valor");
        return sb.ToString();
    }

    public static string Divergences(PropertyMatrix matrix)
    {
        var sb = new StringBuilder();
        var n = matrix.Solution.Projects.Count;
        var divergences = matrix.Divergences.ToList();
        var unsafeRows = matrix.Unsafe.ToList();

        sb.AppendLine("DIVERGENCIAS ENTRE PROYECTOS");
        sb.AppendLine(new string('=', 78));

        var uniform = matrix.Candidates.Where(r => r.Status == UnificationStatus.Uniform).ToList();
        sb.AppendLine($"Iguales en los {n} proyectos: {uniform.Count}");
        foreach (var row in uniform)
            sb.AppendLine($"  {row.Info.DisplayLabel,-38} {Truncate(row.MajorityValue, 24)}  [{row.Key.Scope.Display}]");
        sb.AppendLine();

        if (divergences.Count == 0)
        {
            sb.AppendLine("No hay divergencias: todos los proyectos coinciden en todo lo que se puede editar.");
        }
        else
        {
            sb.AppendLine($"Difieren entre proyectos: {divergences.Count}");
            sb.AppendLine();
            foreach (var row in divergences)
            {
                sb.AppendLine($"  [{row.Key.Scope.Display}] {row.Info.DisplayLabel}  ({row.Key.Name})  —  {row.StatusText}");
                foreach (var group in row.ValuesByProject
                             .GroupBy(kv => kv.Value, StringComparer.Ordinal)
                             .OrderByDescending(g => g.Count()))
                    sb.AppendLine($"      {$"'{Truncate(group.Key, 26)}'",-28} → {group.Count(),2} proyecto(s): {string.Join(", ", group.Select(kv => kv.Key))}");

                if (row.AbsentIn.Count > 0)
                    sb.AppendLine($"      {"(no declarada)",-28} → {row.AbsentIn.Count,2} proyecto(s): {string.Join(", ", row.AbsentIn)}");

                sb.AppendLine($"      para igualarlos:  set <path> {CliScope(row.Key.Scope)}:{row.Key.Name}=<valor>");
                sb.AppendLine();
            }
        }

        var blocked = matrix.Rows.Where(r => r.Status == UnificationStatus.Blocked).ToList();
        if (blocked.Count > 0)
        {
            sb.AppendLine($"Por-proyecto, nunca se editan en masa ({blocked.Count}):");
            sb.AppendLine($"  {string.Join(", ", blocked.Select(r => r.Key.Name).Distinct(StringComparer.OrdinalIgnoreCase))}");
            sb.AppendLine();
        }

        if (unsafeRows.Count > 0)
        {
            sb.AppendLine($"No editables automáticamente ({unsafeRows.Count}):");
            foreach (var row in unsafeRows) sb.AppendLine($"  {row.Key}: {row.UnsafeReason}");
        }

        return sb.ToString();
    }

    /// <summary>Qué pasa al absorber un Common.props, antes de escribir nada.</summary>
    public static string Consolidation(ConsolidationPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("CONSOLIDAR — absorber el Common.props en cada .cwproj");
        sb.AppendLine(new string('=', 78));

        if (plan.Blockers.Count > 0)
        {
            sb.AppendLine("No se aplica nada:");
            foreach (var b in plan.Blockers) sb.AppendLine($"  {b}");
            return sb.ToString();
        }

        sb.AppendLine($"Archivo común : {plan.CommonPropsPath}");
        sb.AppendLine($"Lo importan   : {plan.Afectados.Count} de {plan.Solution.Projects.Count} proyecto(s)");
        sb.AppendLine($"                {string.Join(", ", plan.Afectados.Select(p => p.Name))}");
        sb.AppendLine();

        var pisados = plan.Pisados.ToList();
        if (pisados.Count > 0)
        {
            sb.AppendLine("ATENCIÓN — el archivo decía una cosa y regía otra:");
            sb.AppendLine("Son propiedades que el .cwproj declara pero que el Common.props pisaba, por quedar");
            sb.AppendLine("el PropertyGroup antes del Import. Se conserva el valor que DE VERDAD regía.");
            sb.AppendLine();
            foreach (var g in pisados.GroupBy(c => c.Key).OrderBy(g => g.Key))
            {
                sb.AppendLine($"  [{g.Key}]");
                foreach (var c in g)
                    sb.AppendLine($"    {c.Project,-14} el archivo dice '{c.EnArchivo}' · rige '{c.Efectivo}' -> queda '{c.Efectivo}'");
            }
            sb.AppendLine();
        }

        var absorbidas = plan.Changes.Where(c => c.Accion == ConsolidationAction.Absorber).ToList();
        if (absorbidas.Count > 0)
        {
            sb.AppendLine($"Se escriben en el .cwproj, venían sólo del común ({absorbidas.Count}):");
            foreach (var g in absorbidas.GroupBy(c => c.Project).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"  {g.Key,-14} {string.Join(", ", g.Select(c => $"{c.Key.Scope.Display}/{c.Key.Name}={c.Efectivo}"))}");
            sb.AppendLine();
        }

        var intactas = plan.Changes.Count(c => c.Accion == ConsolidationAction.YaEstaBien);
        if (intactas > 0) sb.AppendLine($"Ya estaban bien y no se tocan: {intactas}");

        sb.AppendLine();
        sb.AppendLine("Además, en cada uno de esos archivos:");
        sb.AppendLine("  - se borra la línea del <Import ... Common.props />");
        if (plan.Options.ReordenarGeneralAlPrincipio)
            sb.AppendLine("  - el PropertyGroup general sube al principio, como lo espera el IDE de Clarion");
        sb.AppendLine($"  - al terminar, se borra {Path.GetFileName(plan.CommonPropsPath)}");
        sb.AppendLine();
        sb.AppendLine("El comportamiento no cambia: cada archivo se reevalúa y tiene que dar exactamente los");
        sb.AppendLine("mismos valores que daba con el Common.props. Si uno solo difiere, no se escribe nada.");

        return sb.ToString();
    }

    /// <summary>Qué va a cambiar en cada .cwproj, antes de escribir nada.</summary>
    public static string BulkEdit(BulkEditPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("CAMBIOS A APLICAR");
        sb.AppendLine(new string('=', 78));

        if (plan.Blockers.Count > 0)
        {
            sb.AppendLine("No se aplica nada:");
            foreach (var b in plan.Blockers) sb.AppendLine($"  {b}");
            return sb.ToString();
        }

        foreach (var a in plan.Assignments)
        {
            var info = Model.PropertyCatalog.Describe(a.Key.Name);
            sb.AppendLine($"{a.Key.Scope.Display} · {info.DisplayLabel}  ({a.Key.Name})  ->  {a.Value}");
            if (info.Tab != Model.IdeTab.None) sb.AppendLine($"    en el IDE: {info.IdePath}");
            if (info.DependsOn is not null)
                sb.AppendLine($"    ojo: sin {info.DependsOn} activo, esta opción no hace nada.");
        }
        sb.AppendLine();

        var efectivos = plan.Effective.ToList();
        if (efectivos.Count == 0)
        {
            sb.AppendLine("Ningún proyecto cambia: todos ya tienen esos valores.");
        }
        else
        {
            sb.AppendLine($"{efectivos.Count} cambio(s) en {plan.TouchedProjects.Count()} proyecto(s):");
            foreach (var porProyecto in efectivos.GroupBy(c => c.Project).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"  {porProyecto.Key}");
                foreach (var c in porProyecto)
                    sb.AppendLine($"    {(c.Action == ChangeAction.Added ? "+" : "~")} {c.Key,-28} {c.BeforeText}  ->  {c.After}");
            }
        }

        var sinCambio = plan.Changes.Count(c => c.Action == ChangeAction.Unchanged);
        if (sinCambio > 0) sb.AppendLine($"\n{sinCambio} ya estaban con el valor pedido.");

        var salteados = plan.Changes.Where(c => c.Action == ChangeAction.Skipped).ToList();
        if (salteados.Count > 0)
        {
            sb.AppendLine($"\nSalteados ({salteados.Count}):");
            foreach (var c in salteados)
                sb.AppendLine($"  {c.Project,-16} {c.Key,-28} {c.Reason}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Tabla de equivalencias entre el nombre MSBuild que vive en el .cwproj y lo que el
    /// usuario ve en el diálogo de propiedades del IDE de Clarion.
    /// </summary>
    public static string Catalog()
    {
        var sb = new StringBuilder();
        sb.AppendLine("PROPIEDADES — equivalencia con el diálogo del IDE de Clarion");
        sb.AppendLine(new string('=', 78));
        sb.AppendLine();

        foreach (var tabGroup in Model.PropertyCatalog.InIdeOrder.GroupBy(p => p.Tab))
        {
            sb.AppendLine($"PESTAÑA: {Model.PropertyInfo.TabLabel(tabGroup.Key)}");
            foreach (var group in tabGroup.GroupBy(p => p.IdeGroup))
            {
                if (!string.IsNullOrEmpty(group.Key)) sb.AppendLine($"  recuadro «{group.Key}»");
                foreach (var info in group)
                {
                    sb.AppendLine($"    {info.IdeLabel,-42} {info.Name}");
                    if (info.Choices.Count > 0)
                        sb.AppendLine($"    {"",-42} valores: {string.Join(" · ", info.Choices)}");
                    if (info.DependsOn is not null)
                        sb.AppendLine($"    {"",-42} depende de {info.DependsOn}: sin eso el IDE lo deshabilita");
                    if (!string.IsNullOrEmpty(info.Guidance))
                    {
                        sb.AppendLine();
                        sb.Append(Wrap(info.Guidance, 72, "      "));
                        sb.AppendLine();
                    }
                }
            }
            sb.AppendLine();
        }

        var ocultas = Model.PropertyCatalog.AllKnown
            .Where(p => p.Tab == Model.IdeTab.None)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        sb.AppendLine("NO APARECEN EN EL DIÁLOGO DEL IDE");
        sb.AppendLine("Existen en el .cwproj, pero no se pueden ver ni editar desde las propiedades del proyecto.");
        foreach (var info in ocultas)
            sb.AppendLine($"    {info.Name,-42} {info.Label}");

        return sb.ToString();
    }

    /// <summary>Cómo se escribe el ámbito en la línea de comandos (el display lleva paréntesis).</summary>
    private static string CliScope(Core.Model.PropertyScope scope) => scope.IsGeneral ? "general" : scope.Configuration!;

    /// <summary>Parte un texto largo en líneas de ancho fijo, con sangría.</summary>
    private static string Wrap(string text, int width, string indent)
    {
        var sb = new StringBuilder();
        var linea = new StringBuilder();
        foreach (var palabra in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (linea.Length > 0 && linea.Length + 1 + palabra.Length > width)
            {
                sb.Append(indent).AppendLine(linea.ToString());
                linea.Clear();
            }
            if (linea.Length > 0) linea.Append(' ');
            linea.Append(palabra);
        }
        if (linea.Length > 0) sb.Append(indent).AppendLine(linea.ToString());
        return sb.ToString();
    }

    private static string Truncate(string value, int max)
    {
        value = value.Replace("\r", "").Replace("\n", " ");
        return value.Length <= max ? value : value[..(max - 1)] + "…";
    }
}
