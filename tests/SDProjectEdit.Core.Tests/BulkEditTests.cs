using System.Xml.Linq;
using SDProjectEdit.Core.Analysis;
using SDProjectEdit.Core.Io;
using SDProjectEdit.Core.Model;
using SDProjectEdit.Core.Planning;

namespace SDProjectEdit.Core.Tests;

/// <summary>
/// El motor que escribe los valores literalmente en cada .cwproj, sin Common.props ni Import.
/// </summary>
public class BulkEditTests
{
    private static readonly BulkEditOptions SinBackup = new() { CreateBackup = false };

    private static PropertyKey Release(string nombre) => new(PropertyScope.For("Release"), nombre);
    private static PropertyKey Debug(string nombre) => new(PropertyScope.For("Debug"), nombre);
    private static PropertyKey General(string nombre) => new(PropertyScope.General, nombre);

    private static BulkEditPlan Plan(SolutionFixture fixture, BulkEditOptions? opciones = null, params Assignment[] a) =>
        BulkEditPlan.Create(SolutionSet.Load(fixture.Root), a, opciones ?? SinBackup);

    private static SolutionFixture TresProyectos()
    {
        var f = new SolutionFixture();
        f.WriteTypicalProject("Uno");
        f.WriteTypicalProject("Dos");
        f.WriteTypicalProject("Tres", releaseVid: "full");
        return f;
    }

    [Fact]
    public void Reemplaza_el_valor_en_todos_los_proyectos()
    {
        using var f = TresProyectos();
        var plan = Plan(f, null, new Assignment(Release("vid"), "min"));

        var resultado = BulkEditExecutor.Apply(plan, dryRun: false);

        Assert.True(resultado.Applied);
        foreach (var n in new[] { "Uno", "Dos", "Tres" })
            Assert.Contains("<vid>min</vid>", f.ReadText(n + ".cwproj"));
    }

    [Fact]
    public void Agrega_la_propiedad_donde_no_estaba()
    {
        using var f = TresProyectos();
        var plan = Plan(f, null, new Assignment(Release("GenerateMap"), "True"));

        BulkEditExecutor.Apply(plan, dryRun: false);

        foreach (var n in new[] { "Uno", "Dos", "Tres" })
            Assert.Contains("<GenerateMap>True</GenerateMap>", f.ReadText(n + ".cwproj"));
    }

    [Fact]
    public void La_propiedad_agregada_cae_dentro_del_PropertyGroup_correcto()
    {
        using var f = TresProyectos();
        BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("GenerateMap"), "True")), dryRun: false);

        var doc = XDocument.Parse(f.ReadText("Uno.cwproj"));
        var ns = (XNamespace)ClarionProjectFile.MsBuildNamespace;
        var grupo = doc.Root!.Elements(ns + "PropertyGroup")
            .Single(g => ((string?)g.Attribute("Condition") ?? "").Contains("'Release'"));

        Assert.Contains(grupo.Elements(), e => e.Name.LocalName == "GenerateMap");
        Assert.DoesNotContain(doc.Root.Elements(ns + "PropertyGroup")
            .Single(g => ((string?)g.Attribute("Condition") ?? "").Contains("'Debug'"))
            .Elements(), e => e.Name.LocalName == "GenerateMap");
    }

    [Fact]
    public void Crea_el_PropertyGroup_cuando_la_configuracion_no_existe()
    {
        using var f = TresProyectos();
        var plan = Plan(f, null, new Assignment(new PropertyKey(PropertyScope.For("Shipping"), "vid"), "off"));

        var resultado = BulkEditExecutor.Apply(plan, dryRun: false);

        Assert.True(resultado.Applied);
        var texto = f.ReadText("Uno.cwproj");
        Assert.Contains("'$(Configuration)' == 'Shipping'", texto);
        Assert.Null(Record.Exception(() => XDocument.Parse(texto)));
    }

    [Fact]
    public void Lo_que_no_se_edita_queda_byte_a_byte_igual()
    {
        using var f = TresProyectos();
        var antes = f.ReadText("Uno.cwproj").Split("\r\n");

        BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("vid"), "min")), dryRun: false);
        var despues = f.ReadText("Uno.cwproj").Split("\r\n");

        // DefineConstants es el canario: un round-trip de XML reescribiria sus entidades.
        var defines = antes.Single(l => l.Contains("DefineConstants"));
        Assert.Contains("&gt;", defines);
        Assert.Contains(defines, despues);

        Assert.Equal(antes.Length, despues.Length);
        foreach (var linea in despues.Where(l => !l.Contains("<vid>")))
            Assert.Contains(linea, antes);
    }

    [Fact]
    public void Preserva_la_indentacion_al_reemplazar()
    {
        using var f = TresProyectos();
        BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("vid"), "min")), dryRun: false);

        Assert.Contains("    <vid>min</vid>", f.ReadText("Uno.cwproj"));
    }

    [Fact]
    public void Un_proyecto_que_ya_tiene_el_valor_no_se_toca()
    {
        using var f = TresProyectos();
        var antes = f.ReadText("Uno.cwproj");

        var plan = Plan(f, null, new Assignment(Release("vid"), "off"));
        BulkEditExecutor.Apply(plan, dryRun: false);

        // Uno y Dos ya tenian off; solo Tres cambia.
        Assert.Equal(antes, f.ReadText("Uno.cwproj"));
        Assert.Single(plan.TouchedProjects);
        Assert.Equal("Tres", plan.TouchedProjects.Single());
    }

    [Fact]
    public void Un_proyecto_excluido_queda_intacto()
    {
        using var f = TresProyectos();
        var antes = f.ReadText("Tres.cwproj");
        var opciones = new BulkEditOptions { CreateBackup = false, Exclude = new HashSet<string>(["Tres"]) };

        var plan = Plan(f, opciones, new Assignment(Release("vid"), "min"));
        BulkEditExecutor.Apply(plan, dryRun: false);

        Assert.Equal(antes, f.ReadText("Tres.cwproj"));
        Assert.Contains(plan.Changes, c => c.Project == "Tres" && c.Action == ChangeAction.Skipped);
        Assert.Contains("<vid>min</vid>", f.ReadText("Uno.cwproj"));
    }

    [Fact]
    public void Una_propiedad_por_proyecto_bloquea_todo()
    {
        using var f = TresProyectos();
        var plan = Plan(f, null, new Assignment(General("DefineConstants"), "loquesea"));

        Assert.False(plan.CanApply);
        Assert.Contains(plan.Blockers, b => b.Contains("DefineConstants"));

        var resultado = BulkEditExecutor.Apply(plan, dryRun: false);
        Assert.False(resultado.Applied);
        Assert.Contains("_ABCDllMode_", f.ReadText("Uno.cwproj"));
    }

    [Fact]
    public void Una_propiedad_no_editable_se_saltea_sin_frenar_al_resto()
    {
        using var f = new SolutionFixture();
        f.WriteTypicalProject("Uno");
        f.WriteProject("Raro",
            "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">",
            "  <PropertyGroup Condition=\" '$(Configuration)' == 'Release' \">",
            "    <vid>",
            "      full",
            "    </vid>",
            "  </PropertyGroup>",
            "</Project>");

        var plan = Plan(f, null, new Assignment(Release("vid"), "min"));
        var resultado = BulkEditExecutor.Apply(plan, dryRun: false);

        Assert.True(resultado.Applied);
        Assert.Contains(plan.Changes, c => c.Project == "Raro" && c.Action == ChangeAction.Skipped);
        Assert.Contains("<vid>min</vid>", f.ReadText("Uno.cwproj"));
        Assert.Contains("      full", f.ReadText("Raro.cwproj"));
    }

    [Fact]
    public void Un_dry_run_no_escribe_nada()
    {
        using var f = TresProyectos();
        var antes = f.ReadText("Uno.cwproj");

        var resultado = BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("vid"), "min")), dryRun: true);

        Assert.False(resultado.Applied);
        Assert.NotEmpty(resultado.Changes);
        Assert.Equal(antes, f.ReadText("Uno.cwproj"));
    }

    [Fact]
    public void Aplicar_dos_veces_el_mismo_valor_es_idempotente()
    {
        using var f = TresProyectos();
        BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("vid"), "min")), dryRun: false);
        var primera = f.ReadText("Uno.cwproj");

        var segunda = BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("vid"), "min")), dryRun: false);

        Assert.Empty(segunda.Changes);
        Assert.Equal(primera, f.ReadText("Uno.cwproj"));
    }

    [Fact]
    public void No_deja_Import_ni_Common_props()
    {
        using var f = TresProyectos();
        BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("GenerateMap"), "True")), dryRun: false);

        Assert.False(File.Exists(Path.Combine(f.Root, "Common.props")));
        Assert.DoesNotContain("Common.props", f.ReadText("Uno.cwproj"));
    }

    [Fact]
    public void Varias_asignaciones_a_la_vez()
    {
        using var f = TresProyectos();
        var plan = Plan(f, null,
            new Assignment(Release("GenerateMap"), "True"),
            new Assignment(Release("line_numbers"), "True"),
            new Assignment(Debug("vid"), "min"));

        BulkEditExecutor.Apply(plan, dryRun: false);

        var texto = f.ReadText("Uno.cwproj");
        Assert.Contains("<GenerateMap>True</GenerateMap>", texto);
        Assert.Contains("<line_numbers>True</line_numbers>", texto);
        Assert.Contains("<vid>min</vid>", texto);
        Assert.Null(Record.Exception(() => XDocument.Parse(texto)));
    }

    [Fact]
    public void El_backup_guarda_los_originales()
    {
        using var f = TresProyectos();
        var antes = f.ReadText("Uno.cwproj");

        BulkEditExecutor.Apply(Plan(f, new BulkEditOptions(), new Assignment(Release("vid"), "min")), dryRun: false);

        var dir = Directory.GetDirectories(Path.Combine(f.Root, ".sdprojectedit", "backup")).Single();
        Assert.Equal(antes, File.ReadAllText(Path.Combine(dir, "Uno.cwproj")).TrimStart('﻿'));
    }

    [Fact]
    public void El_valor_se_escapa_como_XML()
    {
        using var f = TresProyectos();
        BulkEditExecutor.Apply(Plan(f, null, new Assignment(Release("LinkerOptions"), "a < b & c")), dryRun: false);

        var texto = f.ReadText("Uno.cwproj");
        Assert.Contains("&lt;", texto);
        Assert.Contains("&amp;", texto);

        var doc = XDocument.Parse(texto);
        var valor = doc.Descendants().Single(e => e.Name.LocalName == "LinkerOptions").Value;
        Assert.Equal("a < b & c", valor);
    }
}
