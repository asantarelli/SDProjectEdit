using System.Xml.Linq;
using SDProjectEdit.Core.Io;
using SDProjectEdit.Core.Model;

namespace SDProjectEdit.Core.Planning;

/// <summary>
/// Aplica la consolidación. La garantía fuerte está en <see cref="VerificarComportamiento"/>:
/// el archivo resultante se vuelve a evaluar y tiene que dar exactamente los mismos valores
/// efectivos que daba antes, con el Common.props en juego. Si uno solo difiere, no se escribe nada.
/// </summary>
public static class ConsolidationExecutor
{
    public static ApplyResult Apply(ConsolidationPlan plan, bool dryRun)
    {
        var errors = new List<string>(plan.Blockers);
        if (errors.Count > 0) return ApplyResult.Failed(errors);

        var cambios = new List<FileChange>();

        foreach (var project in plan.Afectados)
        {
            var esperado = plan.Efectivos[project.Name];

            var texto = EscribirPropiedades(project, esperado, errors);
            if (texto is null) continue;

            texto = SacarImportYReordenar(project, texto, plan.Options, errors);
            if (texto is null) continue;

            if (!VerificarComportamiento(project, texto, esperado, plan.Options.CommonPropsFileName, errors)) continue;

            cambios.Add(new FileChange(project.Path, project.FileName, texto));
        }

        if (errors.Count > 0) return ApplyResult.Failed(errors);
        if (dryRun) return new ApplyResult { Applied = false, Changes = cambios, Errors = [] };

        string? backupDir = null;
        if (plan.Options.CreateBackup)
        {
            backupDir = Path.Combine(plan.Solution.RootDirectory, ".sdprojectedit", "backup",
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-consolidar");
            Directory.CreateDirectory(backupDir);
            foreach (var c in cambios) File.Copy(c.Path, Path.Combine(backupDir, c.FileName), overwrite: true);
            if (File.Exists(plan.CommonPropsPath))
                File.Copy(plan.CommonPropsPath, Path.Combine(backupDir, Path.GetFileName(plan.CommonPropsPath)), overwrite: true);
        }

        foreach (var c in cambios)
        {
            var format = plan.Solution.Projects.First(p => p.Path == c.Path).Format;
            Escribir(c.Path, c.NewText, format);
        }

        // Recién con todos los .cwproj ya escritos y sin Import, el archivo común queda huérfano.
        if (File.Exists(plan.CommonPropsPath)) File.Delete(plan.CommonPropsPath);

        return new ApplyResult { Applied = true, Changes = cambios, Errors = [], BackupDirectory = backupDir };
    }

    /// <summary>Primera pasada: deja en el .cwproj cada propiedad con el valor que de verdad regía.</summary>
    private static string? EscribirPropiedades(
        ClarionProjectFile project, Dictionary<PropertyKey, string> esperado, List<string> errors)
    {
        var editor = project.CreateEditor();
        var porGrupo = new Dictionary<int, List<string>>();
        var aCrear = new Dictionary<PropertyScope, List<string>>();

        foreach (var (key, valor) in esperado.OrderBy(kv => kv.Key))
        {
            var ocurrencia = project.Find(key);

            if (ocurrencia is not null)
            {
                if (string.Equals(ocurrencia.Value, valor, StringComparison.Ordinal)) continue;

                if (!ocurrencia.IsSafeToRemove)
                {
                    errors.Add($"{project.FileName}: <{key.Name}> ({key.Scope.Display}) no es editable automáticamente " +
                               "(multilínea o con Condition propia). Se aborta para no cambiar el comportamiento.");
                    return null;
                }

                var indent = editor.IndentOf(ocurrencia.LineIndex);
                editor.ReplaceLine(ocurrencia.LineIndex, $"{indent}<{key.Name}>{new XText(valor)}</{key.Name}>");
                continue;
            }

            var grupo = project.PropertyGroups.FirstOrDefault(g => g.ScopeRecognized && g.Scope.Equals(key.Scope));
            if (grupo is not null && grupo.EndLineIndex >= 0)
            {
                var indent = grupo.Element.Elements().Any()
                    ? editor.IndentOf(ClarionProjectFile.LineIndexOf(grupo.Element.Elements().First()))
                    : editor.IndentOf(grupo.StartLineIndex) + project.Format.Indent;

                if (!porGrupo.TryGetValue(grupo.EndLineIndex, out var lista)) porGrupo[grupo.EndLineIndex] = lista = [];
                lista.Add($"{indent}<{key.Name}>{new XText(valor)}</{key.Name}>");
            }
            else
            {
                if (!aCrear.TryGetValue(key.Scope, out var lista)) aCrear[key.Scope] = lista = [];
                lista.Add($"{project.Format.Indent}{project.Format.Indent}<{key.Name}>{new XText(valor)}</{key.Name}>");
            }
        }

        foreach (var (endLine, lineas) in porGrupo) editor.InsertBefore(endLine, [.. lineas]);

        if (aCrear.Count > 0)
        {
            // Los grupos nuevos van pegados al último PropertyGroup del archivo. La segunda pasada
            // saca el Import, así que no hay riesgo de que un Import posterior los pise.
            var ultimo = project.PropertyGroups.Where(g => g.EndLineIndex >= 0).Select(g => g.EndLineIndex).DefaultIfEmpty(-1).Max();
            if (ultimo < 0)
            {
                errors.Add($"{project.FileName}: no se pudo ubicar dónde crear los PropertyGroup que faltan.");
                return null;
            }

            var nuevas = new List<string>();
            foreach (var (scope, props) in aCrear.OrderBy(kv => kv.Key.IsGeneral ? 0 : 1).ThenBy(kv => kv.Key.Display))
            {
                nuevas.Add(scope.IsGeneral
                    ? $"{project.Format.Indent}<PropertyGroup>"
                    : $"{project.Format.Indent}<PropertyGroup Condition=\" '$(Configuration)' == '{scope.Configuration}' \">");
                nuevas.AddRange(props);
                nuevas.Add($"{project.Format.Indent}</PropertyGroup>");
            }
            editor.InsertBefore(ultimo + 1, [.. nuevas]);
        }

        return editor.Build();
    }

    /// <summary>
    /// Segunda pasada, sobre el texto ya editado: borra la línea del Import y, si hace falta, sube
    /// el PropertyGroup general al principio. El IDE de Clarion espera el general primero; con un
    /// PropertyGroup condicional al tope no resuelve el OutputName del proyecto referenciado.
    /// </summary>
    private static string? SacarImportYReordenar(
        ClarionProjectFile original, string texto, ConsolidationOptions options, List<string> errors)
    {
        ClarionProjectFile intermedio;
        try { intermedio = ClarionProjectFile.Parse(original.Path, texto, original.Format); }
        catch (Exception ex)
        {
            errors.Add($"{original.FileName}: el resultado intermedio no se pudo reanalizar ({ex.Message}).");
            return null;
        }

        var editor = new LineEditor(texto, original.Format);

        var import = intermedio.FindCommonPropsImport(options.CommonPropsFileName);
        if (import is not null)
        {
            var linea = ClarionProjectFile.LineIndexOf(import);
            if (linea < 0 || !editor[linea].Trim().StartsWith("<Import", StringComparison.Ordinal))
            {
                errors.Add($"{original.FileName}: no se pudo ubicar la línea del Import para sacarla.");
                return null;
            }
            editor.DeleteLine(linea);
        }

        if (options.ReordenarGeneralAlPrincipio)
        {
            var general = intermedio.PropertyGroups.FirstOrDefault(g => g.Scope.IsGeneral);
            var primerElemento = intermedio.Document.Root!.Elements().FirstOrDefault();

            if (general is not null && primerElemento is not null
                && !ReferenceEquals(general.Element, primerElemento)
                && general.StartLineIndex >= 0 && general.EndLineIndex >= general.StartLineIndex)
            {
                var bloque = Enumerable.Range(general.StartLineIndex, general.EndLineIndex - general.StartLineIndex + 1)
                    .Select(i => editor[i])
                    .ToArray();

                editor.DeleteRange(general.StartLineIndex, general.EndLineIndex);

                var destino = ClarionProjectFile.LineIndexOf(primerElemento);
                if (destino < 0)
                {
                    errors.Add($"{original.FileName}: no se pudo ubicar dónde reubicar el PropertyGroup general.");
                    return null;
                }
                editor.InsertBefore(destino, bloque);
            }
        }

        return editor.Build();
    }

    /// <summary>
    /// La garantía: reevalúa el archivo resultante y compara contra los valores que regían antes.
    /// </summary>
    private static bool VerificarComportamiento(
        ClarionProjectFile original, string texto, Dictionary<PropertyKey, string> esperado,
        string commonPropsFileName, List<string> errors)
    {
        ClarionProjectFile resultado;
        try { resultado = ClarionProjectFile.Parse(original.Path, texto, original.Format); }
        catch (Exception ex)
        {
            errors.Add($"{original.FileName}: el resultado no es XML válido ({ex.Message}). Se aborta sin escribir.");
            return false;
        }

        if (resultado.FindCommonPropsImport(commonPropsFileName) is not null)
        {
            errors.Add($"{original.FileName}: quedó un Import de {commonPropsFileName} después de consolidar.");
            return false;
        }

        // Sin Import, el archivo se evalúa solo: el común ya no participa.
        var vacio = ClarionProjectFile.Parse("vacio", BuildVacio(original.Format), original.Format);
        var ahora = ConsolidationPlan.Evaluar(resultado, vacio, commonPropsFileName);

        var ok = true;
        foreach (var (key, valorEsperado) in esperado)
        {
            if (PropertyCatalog.IsNeverUnify(key.Name) && original.Find(key) is not null) continue;

            var valorAhora = ahora.GetValueOrDefault(key);
            if (!string.Equals(valorAhora, valorEsperado, StringComparison.Ordinal))
            {
                errors.Add($"{original.FileName}: tras consolidar, {key} daría '{valorAhora ?? "(sin definir)"}' " +
                           $"en vez de '{valorEsperado}', que es lo que regía antes. Se aborta.");
                ok = false;
            }
        }

        var primerElemento = resultado.Document.Root!.Elements().FirstOrDefault();
        if (primerElemento is not null && primerElemento.Name.LocalName == "PropertyGroup"
            && primerElemento.Attribute("Condition") is not null)
        {
            errors.Add($"{original.FileName}: el primer PropertyGroup quedó condicional. " +
                       "El IDE de Clarion no resuelve el OutputName así. Se aborta.");
            ok = false;
        }

        return ok;
    }

    private static string BuildVacio(TextFileFormat format) =>
        $"<Project xmlns=\"{ClarionProjectFile.MsBuildNamespace}\">{format.LineEnding}</Project>";

    private static void Escribir(string path, string texto, TextFileFormat format)
    {
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(texto);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        if (format.Utf8Bom) stream.Write([0xEF, 0xBB, 0xBF]);
        stream.Write(bytes);
    }
}
