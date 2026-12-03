using System.Xml.Linq;
using SDProjectEdit.Core.Analysis;
using SDProjectEdit.Core.Io;
using SDProjectEdit.Core.Model;
using SDProjectEdit.Core.Planning;

namespace SDProjectEdit.Core.Tests;

/// <summary>
/// Absorber un Common.props importado. Lo que se preserva es el COMPORTAMIENTO: el valor que
/// de verdad regía, que según dónde caiga el Import puede no ser el que dice el .cwproj.
/// </summary>
public class ConsolidationTests
{
    private static readonly ConsolidationOptions SinBackup = new() { CreateBackup = false };

    private static void WriteCommon(SolutionFixture f, params string[] cuerpo)
    {
        var lineas = new List<string> { "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">" };
        lineas.AddRange(cuerpo);
        lineas.Add("</Project>");
        var texto = string.Join("\r\n", lineas);
        File.WriteAllBytes(Path.Combine(f.Root, "Common.props"),
            [.. new byte[] { 0xEF, 0xBB, 0xBF }, .. System.Text.Encoding.UTF8.GetBytes(texto)]);
    }

    /// <summary>Un .cwproj con el Import en la posición que se le indique.</summary>
    private static string WriteConImport(SolutionFixture f, string nombre, bool importAlPrincipio, string vidRelease = "off")
    {
        var general = new[]
        {
            "  <PropertyGroup>",
            $"    <ProjectGuid>{{{Guid.NewGuid().ToString().ToUpperInvariant()}}}</ProjectGuid>",
            "    <OutputType>Library</OutputType>",
            $"    <OutputName>{nombre.ToUpperInvariant()}</OutputName>",
            "    <DefineConstants>_ABCDllMode_=&gt;1%3b_ABCLinkMode_=&gt;0</DefineConstants>",
            "    <Model>Dll</Model>",
            "  </PropertyGroup>",
        };
        var release = new[]
        {
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            $"    <vid>{vidRelease}</vid>",
            "    <check_stack>True</check_stack>",
            "  </PropertyGroup>",
        };
        var import = new[] { "  <Import Project=\"$(MSBuildThisFileDirectory)Common.props\" />" };

        var lineas = new List<string> { "<Project DefaultTargets=\"Build\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">" };
        if (importAlPrincipio) { lineas.AddRange(import); lineas.AddRange(general); lineas.AddRange(release); }
        else { lineas.AddRange(release); lineas.AddRange(import); lineas.AddRange(general); }
        lineas.AddRange([
            "  <ItemGroup>",
            $"    <Compile Include=\"{nombre}.clw\" />",
            "  </ItemGroup>",
            "</Project>",
        ]);

        return f.WriteProject(nombre, [.. lineas]);
    }

    private static ConsolidationPlan Plan(SolutionFixture f) =>
        ConsolidationPlan.Create(SolutionSet.Load(f.Root), SinBackup);

    [Fact]
    public void Sin_Common_props_no_hay_nada_que_consolidar()
    {
        using var f = new SolutionFixture();
        f.WriteTypicalProject("Uno");

        var plan = Plan(f);

        Assert.Empty(plan.Afectados);
        Assert.False(plan.CanApply);
    }

    [Fact]
    public void El_comun_gana_cuando_el_Import_va_despues_del_grupo()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: false);   // Release, luego Import
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            "    <check_stack>False</check_stack>",
            "  </PropertyGroup>");

        var plan = Plan(f);
        var key = new PropertyKey(PropertyScope.For("Release"), "check_stack");

        // El archivo dice True, pero el comun lo pisa.
        Assert.Equal("False", plan.Efectivos["Uno"][key]);
        Assert.Contains(plan.Pisados, c => c.Key.Equals(key) && c.EnArchivo == "True" && c.Efectivo == "False");
    }

    [Fact]
    public void El_proyecto_gana_cuando_el_Import_va_antes_del_grupo()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: true);    // Import, luego Release
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            "    <check_stack>False</check_stack>",
            "  </PropertyGroup>");

        var plan = Plan(f);
        var key = new PropertyKey(PropertyScope.For("Release"), "check_stack");

        Assert.Equal("True", plan.Efectivos["Uno"][key]);
        Assert.DoesNotContain(plan.Pisados, c => c.Key.Equals(key));
    }

    [Fact]
    public void Consolidar_conserva_el_valor_que_regia_no_el_que_dice_el_archivo()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: false);
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            "    <check_stack>False</check_stack>",
            "  </PropertyGroup>");

        var resultado = ConsolidationExecutor.Apply(Plan(f), dryRun: false);

        Assert.True(resultado.Applied);
        var texto = f.ReadText("Uno.cwproj");
        Assert.Contains("<check_stack>False</check_stack>", texto);
        Assert.DoesNotContain("<check_stack>True</check_stack>", texto);
    }

    [Fact]
    public void Consolidar_saca_el_Import_y_borra_el_comun()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: false);
        WriteConImport(f, "Dos", importAlPrincipio: true);
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Debug' \">",
            "    <vid>full</vid>",
            "  </PropertyGroup>");

        ConsolidationExecutor.Apply(Plan(f), dryRun: false);

        Assert.False(File.Exists(Path.Combine(f.Root, "Common.props")));
        foreach (var n in new[] { "Uno", "Dos" })
            Assert.DoesNotContain("Common.props", f.ReadText(n + ".cwproj"));
    }

    [Fact]
    public void Consolidar_absorbe_lo_que_venia_solo_del_comun()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: true);
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Debug' \">",
            "    <vid>full</vid>",
            "    <check_index>True</check_index>",
            "  </PropertyGroup>");

        ConsolidationExecutor.Apply(Plan(f), dryRun: false);

        var texto = f.ReadText("Uno.cwproj");
        Assert.Contains("<vid>full</vid>", texto);
        Assert.Contains("<check_index>True</check_index>", texto);
        Assert.Contains("'$(Configuration)' == 'Debug'", texto);
    }

    [Fact]
    public void El_PropertyGroup_general_queda_primero()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: false);   // arranca con el grupo Release
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            "    <vid>off</vid>",
            "  </PropertyGroup>");

        ConsolidationExecutor.Apply(Plan(f), dryRun: false);

        var doc = XDocument.Parse(f.ReadText("Uno.cwproj"));
        var primero = doc.Root!.Elements().First();
        Assert.Equal("PropertyGroup", primero.Name.LocalName);
        Assert.Null(primero.Attribute("Condition"));
        Assert.Contains(primero.Elements(), e => e.Name.LocalName == "OutputName");
    }

    [Fact]
    public void Lo_que_no_se_toca_queda_byte_a_byte_igual()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: true);
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Debug' \">",
            "    <vid>full</vid>",
            "  </PropertyGroup>");
        var antes = f.ReadText("Uno.cwproj").Split("\r\n");

        ConsolidationExecutor.Apply(Plan(f), dryRun: false);
        var despues = f.ReadText("Uno.cwproj").Split("\r\n");

        var defines = antes.Single(l => l.Contains("DefineConstants"));
        Assert.Contains("&gt;", defines);
        Assert.Contains(defines, despues);
        Assert.Contains(antes.Single(l => l.Contains("Compile Include")), despues);
    }

    [Fact]
    public void Un_dry_run_no_escribe_ni_borra_nada()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: false);
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            "    <check_stack>False</check_stack>",
            "  </PropertyGroup>");
        var antes = f.ReadText("Uno.cwproj");

        var resultado = ConsolidationExecutor.Apply(Plan(f), dryRun: true);

        Assert.False(resultado.Applied);
        Assert.NotEmpty(resultado.Changes);
        Assert.Equal(antes, f.ReadText("Uno.cwproj"));
        Assert.True(File.Exists(Path.Combine(f.Root, "Common.props")));
    }

    [Fact]
    public void Si_falta_el_Common_props_se_bloquea_con_el_motivo()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: false);
        // sin Common.props: es el estado que hace fallar MSBuild con MSB4019

        var plan = Plan(f);

        Assert.False(plan.CanApply);
        Assert.Contains(plan.Blockers, b => b.Contains("MSB4019"));
    }

    [Fact]
    public void Despues_de_consolidar_set_ya_no_se_bloquea()
    {
        using var f = new SolutionFixture();
        WriteConImport(f, "Uno", importAlPrincipio: false);
        WriteCommon(f,
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            "    <check_stack>False</check_stack>",
            "  </PropertyGroup>");

        var key = new PropertyKey(PropertyScope.For("Release"), "check_stack");
        var antes = BulkEditPlan.Create(SolutionSet.Load(f.Root), [new Assignment(key, "True")],
            new BulkEditOptions { CreateBackup = false });
        Assert.False(antes.CanApply);
        Assert.Contains(antes.Blockers, b => b.Contains("consolidar"));

        ConsolidationExecutor.Apply(Plan(f), dryRun: false);

        var despues = BulkEditPlan.Create(SolutionSet.Load(f.Root), [new Assignment(key, "True")],
            new BulkEditOptions { CreateBackup = false });
        Assert.True(despues.CanApply);
        Assert.True(BulkEditExecutor.Apply(despues, dryRun: false).Applied);
        Assert.Contains("<check_stack>True</check_stack>", f.ReadText("Uno.cwproj"));
    }
}
