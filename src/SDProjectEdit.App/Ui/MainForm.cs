using SDProjectEdit.Core.Analysis;
using SDProjectEdit.Core.Model;
using SDProjectEdit.Core.Planning;
using SDProjectEdit.Core.Reporting;

namespace SDProjectEdit.App.Ui;

/// <summary>
/// Editor en masa de los .cwproj de un solution multi-DLL.
///
/// La grilla se organiza igual que el diálogo de propiedades del IDE de Clarion — misma pestaña,
/// mismo recuadro, misma etiqueta — para que lo que se ve acá se pueda relacionar de un vistazo
/// con lo que se ve allá. Los valores se escriben literalmente en cada .cwproj: no se usa
/// Common.props ni Import, porque el IDE los descarta al guardar y desincroniza ese proyecto.
/// </summary>
internal sealed class MainForm : Form
{
    private readonly TextBox _pathBox = new() { Dock = DockStyle.Fill };
    private readonly Button _browseButton = new() { Text = "Examinar…", Dock = DockStyle.Fill };
    private readonly Button _analyzeButton = new() { Text = "Analizar", Dock = DockStyle.Fill };

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly DataGridView _grid = new();
    private readonly DataGridView _detailGrid = new();
    private readonly CheckedListBox _projectsList = new() { Dock = DockStyle.Fill, CheckOnClick = true };
    private readonly RichTextBox _helpBox = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BorderStyle = BorderStyle.None,
        BackColor = SystemColors.Info,
        ScrollBars = RichTextBoxScrollBars.Vertical,
    };

    private readonly TextBox _surveyText = CreateMonospaceBox();
    private readonly TextBox _changesText = CreateMonospaceBox();
    private readonly TextBox _catalogText = CreateMonospaceBox();

    private readonly CheckBox _onlyIde = new()
    {
        Text = "Mostrar sólo lo que el IDE expone en el diálogo de propiedades",
        Checked = true,
        AutoSize = true,
    };
    private readonly CheckBox _backup = new() { Text = "Hacer backup", Checked = true, AutoSize = true };

    private readonly Button _consolidateButton = new() { Text = "Consolidar Common.props…", Width = 210, Enabled = false };
    private readonly Button _previewButton = new() { Text = "Ver cambios", Width = 120, Enabled = false };
    private readonly Button _applyButton = new() { Text = "Aplicar…", Width = 120, Enabled = false };
    private readonly Button _clearButton = new() { Text = "Limpiar valores", Width = 130, Enabled = false };

    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _statusLabel = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };

    private PropertyMatrix? _matrix;

    private const string ColNuevo = "nuevo";

    public MainForm(string? initialPath)
    {
        Text = "SDProjectEdit — Editor de proyectos multi-DLL de Clarion";
        Width = 1280;
        Height = 820;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1000, 640);

        LoadIcon();
        BuildLayout();
        WireEvents();
        _catalogText.Text = TextReport.Catalog().Replace("\n", "\r\n");

        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            _pathBox.Text = initialPath;
            Shown += (_, _) => Analyze();
        }
        else
        {
            SetStatus("Elegí la carpeta del solution y tocá Analizar.");
        }
    }

    /// <summary>El icono va embebido: con publish de un solo archivo no hay .ico al lado del exe.</summary>
    private void LoadIcon()
    {
        try
        {
            using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("SDProjectEdit.Icon.ico");
            if (stream is not null) Icon = new Icon(stream);
        }
        catch
        {
            // Sin icono la ventana funciona igual; no vale abortar el arranque por esto.
        }
    }

    // ---- layout --------------------------------------------------------------------------

    private static TextBox CreateMonospaceBox() => new()
    {
        Multiline = true,
        ReadOnly = true,
        Dock = DockStyle.Fill,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Font = new Font("Consolas", 9f),
        BackColor = SystemColors.Window,
    };

    private void BuildLayout()
    {
        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 4, Padding = new Padding(6, 6, 6, 0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        top.Controls.Add(new Label { Text = "Solution / carpeta:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        top.Controls.Add(_pathBox, 1, 0);
        top.Controls.Add(_browseButton, 2, 0);
        top.Controls.Add(_analyzeButton, 3, 0);

        _tabs.TabPages.Add(BuildPropertiesTab());
        _tabs.TabPages.Add(BuildTextTab("Relevamiento", _surveyText));
        _tabs.TabPages.Add(BuildTextTab("Cambios", _changesText));
        _tabs.TabPages.Add(BuildTextTab("Equivalencias con el IDE", _catalogText));

        var buttonBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(6),
        };
        buttonBar.Controls.AddRange([_applyButton, _previewButton, _clearButton, _backup,
            new Label { Width = 24 }, _consolidateButton]);

        _status.Items.Add(_statusLabel);
        _status.Dock = DockStyle.Bottom;

        Controls.Add(_tabs);
        Controls.Add(buttonBar);
        Controls.Add(top);
        Controls.Add(_status);
    }

    private TabPage BuildPropertiesTab()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;

        _grid.Columns.AddRange([
            new DataGridViewTextBoxColumn { Name = "scope",   HeaderText = "Configuración", ReadOnly = true, FillWeight = 55 },
            new DataGridViewTextBoxColumn { Name = "ubic",    HeaderText = "En el IDE",     ReadOnly = true, FillWeight = 105 },
            new DataGridViewTextBoxColumn { Name = "etiqueta",HeaderText = "Opción",        ReadOnly = true, FillWeight = 135 },
            new DataGridViewTextBoxColumn { Name = "msbuild", HeaderText = "MSBuild",       ReadOnly = true, FillWeight = 70 },
            new DataGridViewTextBoxColumn { Name = "estado",  HeaderText = "Estado",        ReadOnly = true, FillWeight = 70 },
            new DataGridViewTextBoxColumn { Name = "presente",HeaderText = "En",            ReadOnly = true, FillWeight = 35 },
            new DataGridViewTextBoxColumn { Name = "actual",  HeaderText = "Valor actual",  ReadOnly = true, FillWeight = 85 },
            new DataGridViewTextBoxColumn { Name = ColNuevo,  HeaderText = "Poner en todos",FillWeight = 85 },
        ]);

        _detailGrid.Dock = DockStyle.Fill;
        _detailGrid.ReadOnly = true;
        _detailGrid.AllowUserToAddRows = false;
        _detailGrid.RowHeadersVisible = false;
        _detailGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _detailGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _detailGrid.Columns.AddRange([
            new DataGridViewTextBoxColumn { Name = "project", HeaderText = "Proyecto", FillWeight = 90 },
            new DataGridViewTextBoxColumn { Name = "current", HeaderText = "Valor actual", FillWeight = 110 },
            new DataGridViewTextBoxColumn { Name = "after",   HeaderText = "Quedaría", FillWeight = 110 },
        ]);

        var abajo = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        abajo.HandleCreated += (_, _) =>
        {
            var destino = Math.Min(760, Math.Max(abajo.Panel1MinSize, abajo.Width - abajo.Panel2MinSize - abajo.SplitterWidth));
            if (destino > 0) abajo.SplitterDistance = destino;
        };

        var ayuda = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 0, 0, 0), BackColor = SystemColors.Info };
        ayuda.Controls.Add(_helpBox);
        ayuda.Controls.Add(new Label
        {
            Dock = DockStyle.Top,
            Height = 22,
            Text = "Para qué sirve",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(Font, FontStyle.Bold),
            BackColor = SystemColors.Info,
        });

        var detalleGrilla = new Panel { Dock = DockStyle.Fill };
        detalleGrilla.Controls.Add(_detailGrid);
        detalleGrilla.Controls.Add(new Label
        {
            Dock = DockStyle.Top,
            Height = 22,
            Text = "Detalle por proyecto",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(Font, FontStyle.Bold),
        });

        var detalle = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        detalle.HandleCreated += (_, _) =>
        {
            var destino = Math.Min(150, Math.Max(detalle.Panel1MinSize, detalle.Height - detalle.Panel2MinSize - detalle.SplitterWidth));
            if (destino > 0) detalle.SplitterDistance = destino;
        };
        detalle.Panel1.Controls.Add(ayuda);
        detalle.Panel2.Controls.Add(detalleGrilla);

        var proyectos = new Panel { Dock = DockStyle.Fill };
        proyectos.Controls.Add(_projectsList);
        proyectos.Controls.Add(new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Text = "Proyectos a modificar\n(destildá los que querés dejar como están)",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(Font, FontStyle.Bold),
        });

        abajo.Panel1.Controls.Add(detalle);
        abajo.Panel2.Controls.Add(proyectos);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.HandleCreated += (_, _) =>
        {
            var destino = Math.Min(420, Math.Max(split.Panel1MinSize, split.Height - split.Panel2MinSize - split.SplitterWidth));
            if (destino > 0) split.SplitterDistance = destino;
        };
        split.Panel1.Controls.Add(_grid);
        split.Panel2.Controls.Add(abajo);

        var page = new TabPage("Propiedades");
        page.Controls.Add(split);
        page.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 26, Controls = { _onlyIde } });
        return page;
    }

    private static TabPage BuildTextTab(string title, Control content)
    {
        var page = new TabPage(title);
        page.Controls.Add(content);
        return page;
    }

    private void WireEvents()
    {
        _browseButton.Click += (_, _) => Browse();
        _analyzeButton.Click += (_, _) => Analyze();
        _previewButton.Click += (_, _) => ShowChanges();
        _applyButton.Click += (_, _) => ApplyChanges();
        _clearButton.Click += (_, _) => ClearPending();
        _consolidateButton.Click += (_, _) => ConsolidateCommon();
        _onlyIde.CheckedChanged += (_, _) => PopulateGrid();
        _grid.SelectionChanged += (_, _) => UpdateDetail();
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += (_, e) => { if (e.RowIndex >= 0) { MarkPending(e.RowIndex); UpdateDetail(); } };
        _grid.DataError += (_, e) => e.ThrowException = false;
        _projectsList.ItemCheck += (_, _) => BeginInvoke(UpdateDetail);
    }

    private void SetStatus(string message) => _statusLabel.Text = message;

    // ---- análisis ------------------------------------------------------------------------

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = "Carpeta raíz del solution Clarion", UseDescriptionForTitle = true };
        if (Directory.Exists(_pathBox.Text)) dialog.SelectedPath = _pathBox.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK) _pathBox.Text = dialog.SelectedPath;
    }

    private void Analyze()
    {
        var path = _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path) || !(Directory.Exists(path) || File.Exists(path)))
        {
            MessageBox.Show(this, "Indicá una carpeta, un .sln o un .cwproj existente.", "Path inválido",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            UseWaitCursor = true;
            var solution = SolutionSet.Load(path);
            if (solution.Projects.Count == 0)
            {
                MessageBox.Show(this, $"No se encontró ningún .cwproj en {solution.RootDirectory}.", "Sin proyectos",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _matrix = PropertyMatrix.Build(solution);
            _surveyText.Text = (TextReport.Survey(_matrix) + "\n" + TextReport.Divergences(_matrix)).Replace("\n", "\r\n");
            _changesText.Clear();

            _projectsList.Items.Clear();
            foreach (var p in solution.Projects) _projectsList.Items.Add(p.Name, isChecked: true);

            PopulateGrid();
            _previewButton.Enabled = _applyButton.Enabled = _clearButton.Enabled = true;

            // Un Common.props importado tapa el valor real de las propiedades según dónde caiga
            // el Import, así que conviene desarmarlo antes de editar nada.
            var conImport = solution.Projects.Count(p => p.FindCommonPropsImport("Common.props") is not null);
            _consolidateButton.Enabled = conImport > 0;
            _consolidateButton.Text = conImport > 0
                ? $"Consolidar Common.props ({conImport})…"
                : "Consolidar Common.props…";
            _consolidateButton.BackColor = conImport > 0 ? Color.FromArgb(255, 235, 180) : SystemColors.Control;
            _consolidateButton.UseVisualStyleBackColor = conImport == 0;

            var divergencias = _matrix.Divergences.Count();
            SetStatus($"{solution.Projects.Count} proyectos · {_matrix.Rows.Count} propiedades · " +
                      $"{divergencias} divergencia(s)" +
                      (conImport > 0 ? $" · ATENCIÓN: {conImport} importan Common.props, conviene consolidar primero" : "") +
                      (solution.Warnings.Count > 0 ? $" · {solution.Warnings.Count} aviso(s), ver Relevamiento" : ""));
            _tabs.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "No se pudo analizar", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    private void PopulateGrid()
    {
        if (_matrix is null) return;

        var pendientes = CollectAssignments().ToDictionary(a => a.Key, a => a.Value);
        _grid.Rows.Clear();

        var filas = _matrix.Rows
            .Where(r => !_onlyIde.Checked || r.Info.Tab != IdeTab.None)
            .OrderBy(r => r.Key.Scope.IsGeneral ? 0 : 1)
            .ThenBy(r => r.Key.Scope.Display, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Info.IdeOrder == 0 ? int.MaxValue : r.Info.IdeOrder)
            .ThenBy(r => r.Key.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var row in filas)
        {
            var info = row.Info;
            var ubicacion = info.Tab == IdeTab.None
                ? "(no está en el diálogo)"
                : string.Join(" › ", new[] { PropertyInfo.TabLabel(info.Tab), info.IdeGroup }.Where(s => !string.IsNullOrEmpty(s)));

            var actual = row.DistinctValues.Count == 1
                ? row.DistinctValues[0]
                : $"({row.DistinctValues.Count} valores distintos)";

            var index = _grid.Rows.Add(
                row.Key.Scope.Display,
                ubicacion,
                info.DisplayLabel,
                row.Key.Name,
                row.Status == UnificationStatus.Blocked ? "Por-proyecto" : row.StatusText,
                $"{row.PresentIn.Count}/{_matrix.Solution.Projects.Count}",
                actual,
                "");

            var gridRow = _grid.Rows[index];
            gridRow.Tag = row;
            gridRow.Cells["etiqueta"].ToolTipText = info.Description;

            if (row.Status == UnificationStatus.Blocked)
            {
                gridRow.Cells[ColNuevo].ReadOnly = true;
                gridRow.DefaultCellStyle.BackColor = SystemColors.Control;
                gridRow.DefaultCellStyle.ForeColor = SystemColors.GrayText;
                gridRow.Cells["estado"].ToolTipText =
                    "Identifica al proyecto o define qué linkea. Nunca se edita en masa.";
                continue;
            }

            // Si la propiedad tiene valores fijos, la celda es un combo — como en el IDE.
            if (info.Choices.Count > 0)
            {
                var combo = new DataGridViewComboBoxCell { FlatStyle = FlatStyle.Flat };
                combo.Items.Add("");
                foreach (var c in info.Choices) combo.Items.Add(c);
                combo.Value = "";
                gridRow.Cells[ColNuevo] = combo;
            }

            if (pendientes.TryGetValue(row.Key, out var pendiente))
            {
                gridRow.Cells[ColNuevo].Value = pendiente;
                MarkPending(index);
            }

            if (row.NeedsDecision) gridRow.Cells["estado"].Style.BackColor = Color.FromArgb(255, 248, 225);
        }

        UpdateDetail();
    }

    /// <summary>Resalta las filas en las que el usuario dejó un valor para aplicar.</summary>
    private void MarkPending(int rowIndex)
    {
        var fila = _grid.Rows[rowIndex];
        var tiene = !string.IsNullOrWhiteSpace(fila.Cells[ColNuevo].Value as string);
        fila.Cells[ColNuevo].Style.BackColor = tiene ? Color.FromArgb(220, 245, 220) : Color.Empty;
        fila.Cells[ColNuevo].Style.Font = tiene ? new Font(_grid.Font, FontStyle.Bold) : null;
    }

    private void ClearPending()
    {
        foreach (DataGridViewRow fila in _grid.Rows)
        {
            if (fila.Cells[ColNuevo].ReadOnly) continue;
            fila.Cells[ColNuevo].Value = "";
            MarkPending(fila.Index);
        }
        UpdateDetail();
        SetStatus("Valores pendientes borrados. No se escribió nada.");
    }

    /// <summary>Arma la ayuda de la propiedad seleccionada: qué es, qué valores toma y qué conviene.</summary>
    private void UpdateHelp(PropertyRow? row)
    {
        _helpBox.Clear();
        if (row is null)
        {
            _helpBox.SelectionColor = SystemColors.GrayText;
            _helpBox.AppendText("Pará el cursor sobre una propiedad para ver qué hace en Clarion.");
            return;
        }

        var info = row.Info;
        var negrita = new Font(_helpBox.Font, FontStyle.Bold);
        var normal = new Font(_helpBox.Font, FontStyle.Regular);

        _helpBox.SelectionFont = negrita;
        _helpBox.AppendText(info.DisplayLabel);
        _helpBox.SelectionFont = normal;
        _helpBox.SelectionColor = SystemColors.GrayText;
        _helpBox.AppendText($"   ·   {info.IdePath}   ·   MSBuild: {info.Name}\n\n");

        _helpBox.SelectionColor = SystemColors.InfoText;
        _helpBox.AppendText(info.Description + "\n");

        if (info.Choices.Count > 0)
        {
            _helpBox.SelectionColor = SystemColors.GrayText;
            _helpBox.AppendText($"Valores: {string.Join("  ·  ", info.Choices)}\n");
        }

        if (info.DependsOn is not null)
        {
            _helpBox.SelectionColor = Color.FromArgb(176, 0, 32);
            _helpBox.AppendText($"Depende de {info.DependsOn}: si está apagado, esto no hace nada.\n");
        }

        if (row.Status == UnificationStatus.Blocked)
        {
            _helpBox.SelectionColor = Color.FromArgb(176, 0, 32);
            _helpBox.AppendText("Es por-proyecto: la herramienta nunca la edita en masa.\n");
        }

        if (!string.IsNullOrEmpty(info.Guidance))
        {
            _helpBox.SelectionColor = SystemColors.InfoText;
            _helpBox.AppendText("\n" + info.Guidance);
        }

        _helpBox.SelectionStart = 0;
        _helpBox.ScrollToCaret();
    }

    private void UpdateDetail()
    {
        _detailGrid.Rows.Clear();
        UpdateHelp(_grid.CurrentRow?.Tag as PropertyRow);
        if (_grid.CurrentRow?.Tag is not PropertyRow row || _matrix is null) return;

        var nuevo = _grid.CurrentRow.Cells[ColNuevo].Value as string;
        var excluidos = ExcludedProjects();

        foreach (var project in _matrix.Solution.Projects)
        {
            var actual = row.ValuesByProject.GetValueOrDefault(project.Name);
            string queda;

            if (string.IsNullOrWhiteSpace(nuevo)) queda = actual ?? "(no definida)";
            else if (excluidos.Contains(project.Name)) queda = $"{actual ?? "(no definida)"}  (excluido)";
            else queda = nuevo;

            var index = _detailGrid.Rows.Add(project.Name, actual ?? "(no definida)", queda);
            if ((actual ?? "") != queda && !queda.EndsWith("(excluido)"))
                _detailGrid.Rows[index].DefaultCellStyle.ForeColor = Color.FromArgb(176, 0, 32);
        }
    }

    private HashSet<string> ExcludedProjects()
    {
        var excluidos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _projectsList.Items.Count; i++)
            if (!_projectsList.GetItemChecked(i))
                excluidos.Add((string)_projectsList.Items[i]);
        return excluidos;
    }

    private List<Assignment> CollectAssignments() => _grid.Rows
        .Cast<DataGridViewRow>()
        .Where(r => r.Tag is PropertyRow)
        .Select(r => (Row: (PropertyRow)r.Tag!, Valor: r.Cells[ColNuevo].Value as string))
        .Where(x => !string.IsNullOrWhiteSpace(x.Valor))
        .Select(x => new Assignment(x.Row.Key, x.Valor!.Trim()))
        .ToList();

    // ---- aplicar -------------------------------------------------------------------------

    private BulkEditPlan? BuildPlan()
    {
        if (_matrix is null) return null;
        var asignaciones = CollectAssignments();
        if (asignaciones.Count == 0)
        {
            MessageBox.Show(this,
                "No hay nada que aplicar.\n\nEscribí el valor que querés en la columna «Poner en todos», " +
                "en las filas que quieras cambiar.",
                "Sin cambios", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }

        return BulkEditPlan.Create(_matrix.Solution, asignaciones, new BulkEditOptions
        {
            CreateBackup = _backup.Checked,
            Exclude = ExcludedProjects(),
        });
    }

    /// <summary>
    /// Absorbe un Common.props heredado: escribe en cada .cwproj los valores que de verdad regían,
    /// saca el Import y borra el archivo común. Preserva el comportamiento, no el texto.
    /// </summary>
    private void ConsolidateCommon()
    {
        if (_matrix is null) return;

        var plan = ConsolidationPlan.Create(_matrix.Solution,
            new ConsolidationOptions { CreateBackup = _backup.Checked });

        _changesText.Text = TextReport.Consolidation(plan).Replace("\n", "\r\n");
        _tabs.SelectedIndex = 2;

        if (plan.Afectados.Count == 0)
        {
            MessageBox.Show(this, "Ningún .cwproj importa Common.props: no hay nada que consolidar.",
                "Sin cambios", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (!plan.CanApply)
        {
            MessageBox.Show(this, string.Join("\n\n", plan.Blockers), "No se puede consolidar",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var simulacion = ConsolidationExecutor.Apply(plan, dryRun: true);
        if (simulacion.Errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", simulacion.Errors),
                "Falló la simulación, no se escribió nada", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var pisados = plan.Pisados.ToList();
        var resumen = $"Se van a reescribir {simulacion.Changes.Count} .cwproj y borrar " +
                      $"{Path.GetFileName(plan.CommonPropsPath)}.\n\n" +
                      $"Proyectos: {string.Join(", ", plan.Afectados.Select(p => p.Name))}";

        if (pisados.Count > 0)
        {
            resumen += $"\n\nEn {pisados.Count} caso(s) el archivo decía una cosa y regía otra. Se conserva " +
                       "el valor que DE VERDAD regía:\n" +
                       string.Join("\n", pisados.Take(10)
                           .Select(c => $"  {c.Project} · {c.Key}: decía '{c.EnArchivo}', queda '{c.Efectivo}'")) +
                       (pisados.Count > 10 ? $"\n  … y {pisados.Count - 10} más (ver la pestaña Cambios)." : "");
        }

        resumen += "\n\nEl comportamiento no cambia: se verifica archivo por archivo antes de escribir." +
                   (plan.Options.CreateBackup ? "\nSe hace backup de los originales." : "\n\nSIN BACKUP.") +
                   "\n\n¿Continuar?";

        if (MessageBox.Show(this, resumen, "Confirmar consolidación", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        var ideAbierto = ClarionIde.Abiertos();
        if (ideAbierto.Count > 0
            && MessageBox.Show(this, ClarionIde.Advertencia(ideAbierto).Replace("--force lo saltea.", "podés seguir igual.")
                   + "\n\n¿Seguir de todas formas?",
                   "El IDE de Clarion está abierto", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        var resultado = ConsolidationExecutor.Apply(plan, dryRun: false);
        if (!resultado.Applied)
        {
            MessageBox.Show(this, string.Join("\n", resultado.Errors), "No se escribió nada",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        MessageBox.Show(this,
            $"{resultado.Changes.Count} archivo(s) consolidados, y {Path.GetFileName(plan.CommonPropsPath)} borrado." +
            (resultado.BackupDirectory is not null ? $"\nBackup: {resultado.BackupDirectory}" : "") +
            "\n\nCorré un Rebuild Solution completo para validar.",
            "Listo", MessageBoxButtons.OK, MessageBoxIcon.Information);

        Analyze();
    }

    private void ShowChanges()
    {
        var plan = BuildPlan();
        if (plan is null) return;

        _changesText.Text = TextReport.BulkEdit(plan).Replace("\n", "\r\n");
        _tabs.SelectedIndex = 2;
        SetStatus(plan.CanApply
            ? $"{plan.Effective.Count()} cambio(s) en {plan.TouchedProjects.Count()} proyecto(s). Nada escrito todavía."
            : $"El plan tiene {plan.Blockers.Count} bloqueo(s).");
    }

    private void ApplyChanges()
    {
        var plan = BuildPlan();
        if (plan is null) return;

        _changesText.Text = TextReport.BulkEdit(plan).Replace("\n", "\r\n");

        if (!plan.CanApply)
        {
            _tabs.SelectedIndex = 2;
            MessageBox.Show(this, string.Join("\n", plan.Blockers), "No se puede aplicar",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (!plan.Effective.Any())
        {
            MessageBox.Show(this, "Todos los proyectos ya tienen esos valores. No hay nada que escribir.",
                "Sin cambios", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var simulacion = BulkEditExecutor.Apply(plan, dryRun: true);
        if (simulacion.Errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", simulacion.Errors),
                "Falló la simulación, no se escribió nada", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var ideAbierto = ClarionIde.Abiertos();
        if (ideAbierto.Count > 0
            && MessageBox.Show(this, ClarionIde.Advertencia(ideAbierto).Replace("--force lo saltea.", "podés seguir igual.")
                   + "\n\n¿Seguir de todas formas?",
                   "El IDE de Clarion está abierto", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        var cambios = plan.Effective.ToList();
        var resumen = $"Se van a modificar {simulacion.Changes.Count} archivo(s), con {cambios.Count} cambio(s):\n\n" +
                      string.Join("\n", cambios.Take(18).Select(c =>
                          $"  {c.Project} · {c.Key}: {c.BeforeText} -> {c.After}")) +
                      (cambios.Count > 18 ? $"\n  … y {cambios.Count - 18} más (ver la pestaña Cambios)." : "");

        var excluidos = ExcludedProjects();
        if (excluidos.Count > 0) resumen += $"\n\nQuedan afuera: {string.Join(", ", excluidos)}";

        resumen += plan.Options.CreateBackup
            ? "\n\nSe hace backup de los originales en .sdprojectedit\\backup\\."
            : "\n\nSIN BACKUP.";
        resumen += "\n\n¿Continuar?";

        if (MessageBox.Show(this, resumen, "Confirmar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        var resultado = BulkEditExecutor.Apply(plan, dryRun: false);
        if (!resultado.Applied)
        {
            MessageBox.Show(this, string.Join("\n", resultado.Errors), "No se escribió nada",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        MessageBox.Show(this,
            $"{resultado.Changes.Count} archivo(s) escritos." +
            (resultado.BackupDirectory is not null ? $"\nBackup: {resultado.BackupDirectory}" : "") +
            "\n\nCorré un Rebuild Solution completo para validar.",
            "Listo", MessageBoxButtons.OK, MessageBoxIcon.Information);

        Analyze();
    }
}
