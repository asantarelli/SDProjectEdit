using SDProjectEdit.Core.Model;

namespace SDProjectEdit.App.Cli;

internal sealed class CliOptions
{
    public string? Path { get; private set; }
    public bool AssumeYes { get; private set; }
    public bool DryRun { get; private set; }
    public bool IncludeOrphans { get; private set; }
    public bool Recursive { get; private set; }
    public bool NoBackup { get; private set; }

    /// <summary>Escribir aunque el IDE de Clarion esté abierto.</summary>
    public bool Force { get; private set; }

    /// <summary>Los Ambito:Propiedad=Valor que se van a escribir en todos los .cwproj.</summary>
    public List<(PropertyKey Key, string Value)> Assignments { get; } = [];

    /// <summary>Proyectos que quedan afuera de una edición en masa, por nombre.</summary>
    public HashSet<string> Exclude { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static CliOptions Parse(string[] args, out string? error)
    {
        var options = new CliOptions();
        error = null;

        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--yes" or "-y": options.AssumeYes = true; continue;
                case "--dry-run": options.DryRun = true; continue;
                case "--all": options.IncludeOrphans = true; continue;
                case "--recursive": options.Recursive = true; continue;
                case "--no-backup": options.NoBackup = true; continue;
                case "--force": options.Force = true; continue;
                case "--gui": continue;

                case "--excepto" or "--except":
                    if (!TryNext(args, ref i, out var excluidos))
                    {
                        error = "--excepto necesita uno o más nombres de proyecto separados por coma.";
                        return options;
                    }
                    foreach (var nombre in excluidos.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        options.Exclude.Add(nombre);
                    continue;
            }

            if (arg.StartsWith('-')) { error = $"opción desconocida '{arg}'."; return options; }

            // Posicional: el primero es el path; el resto son asignaciones Ambito:Propiedad=Valor.
            if (options.Path is null) { options.Path = arg; continue; }

            if (!TryParseAssignment(arg, out var key, out var value, out var problema)) { error = problema; return options; }
            options.Assignments.Add((key, value));
        }

        return options;
    }

    private static bool TryNext(string[] args, ref int i, out string value)
    {
        if (i + 1 >= args.Length) { value = ""; return false; }
        value = args[++i];
        return true;
    }

    /// <summary>Interpreta 'Ambito:Propiedad=Valor', donde Ambito es 'general' o una Configuration.</summary>
    private static bool TryParseAssignment(string spec, out PropertyKey key, out string value, out string? error)
    {
        key = default;
        value = "";
        error = null;

        var igual = spec.IndexOf('=');
        if (igual < 0)
        {
            error = $"'{spec}' necesita un valor: Ambito:Propiedad=Valor (por ejemplo Release:GenerateMap=True).";
            return false;
        }

        var izquierda = spec[..igual];
        value = spec[(igual + 1)..];

        var dosPuntos = izquierda.IndexOf(':');
        if (dosPuntos <= 0 || dosPuntos == izquierda.Length - 1)
        {
            error = $"'{spec}' no tiene la forma Ambito:Propiedad=Valor (por ejemplo Release:GenerateMap=True).";
            return false;
        }

        var ambito = izquierda[..dosPuntos].Trim();
        var nombre = izquierda[(dosPuntos + 1)..].Trim();
        if (nombre.Length == 0) { error = $"'{spec}': falta el nombre de la propiedad."; return false; }

        var scope = ambito.Equals("general", StringComparison.OrdinalIgnoreCase) || ambito == "*"
            ? PropertyScope.General
            : PropertyScope.For(ambito);

        key = new PropertyKey(scope, nombre);
        return true;
    }
}
