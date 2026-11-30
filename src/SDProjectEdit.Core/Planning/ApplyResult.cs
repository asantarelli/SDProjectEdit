namespace SDProjectEdit.Core.Planning;

/// <summary>Un archivo que se va a reescribir, con su contenido ya armado y validado en memoria.</summary>
public sealed record FileChange(string Path, string FileName, string NewText);

/// <summary>
/// Resultado de aplicar un plan. Si <see cref="Errors"/> trae algo, no se escribió ningún archivo:
/// o se escriben todos o no se escribe ninguno.
/// </summary>
public sealed class ApplyResult
{
    public required bool Applied { get; init; }
    public required IReadOnlyList<FileChange> Changes { get; init; }
    public required IReadOnlyList<string> Errors { get; init; }
    public string? BackupDirectory { get; init; }

    public static ApplyResult Failed(IReadOnlyList<string> errors) =>
        new() { Applied = false, Changes = [], Errors = errors };
}
