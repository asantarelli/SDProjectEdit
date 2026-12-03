using System.Diagnostics;

namespace SDProjectEdit.App;

/// <summary>
/// Detecta si el IDE de Clarion está corriendo.
///
/// El IDE mantiene los .cwproj del solution cargados en memoria y los reescribe desde esa copia
/// al compilar o al guardar, pisando lo que haya en disco. Editar los archivos con el IDE abierto
/// hace que los cambios se pierdan sin aviso — y si de paso se borró un Common.props que el IDE
/// vuelve a referenciar, el solution queda sin compilar con un MSB4019.
/// </summary>
internal static class ClarionIde
{
    private static readonly string[] Procesos = ["Clarion", "ClarionCL", "PrjServer", "Clarion11", "Clarion12"];

    /// <summary>Los procesos del IDE que estén corriendo ahora, por nombre y PID.</summary>
    public static IReadOnlyList<string> Abiertos()
    {
        var encontrados = new List<string>();
        foreach (var nombre in Procesos)
        {
            Process[] procesos;
            try { procesos = Process.GetProcessesByName(nombre); }
            catch { continue; }   // sin permisos para enumerar: no es motivo para frenar

            foreach (var p in procesos)
            {
                try { encontrados.Add($"{p.ProcessName} (PID {p.Id})"); }
                catch { /* el proceso terminó mientras lo leíamos */ }
                finally { p.Dispose(); }
            }
        }
        return encontrados;
    }

    public static string Advertencia(IReadOnlyList<string> abiertos) =>
        $"El IDE de Clarion está abierto: {string.Join(", ", abiertos)}.\n" +
        "Tiene los .cwproj cargados en memoria y los reescribe desde ahí al compilar o guardar, así\n" +
        "que pisaría lo que escribamos ahora y los cambios se perderían sin aviso.\n" +
        "Cerrá Clarion y volvé a correrlo. Si sabés lo que hacés, --force lo saltea.";
}
