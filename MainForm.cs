using System.Diagnostics;

namespace KenshiWorldMapTool;

public sealed class MainForm : Form
{
    readonly TextBox _txtKenshi = new();
    readonly TextBox _txtModName = new() { Text = "MyCustomWorld" };
    readonly TextBox _txtOutput = new();
    readonly TextBox _txtHeightmap = new();
    readonly CheckBox _chkBuildings = new() { Text = "Clear vanilla placed buildings (13,049 buildings across 453 zones)", Checked = true, AutoSize = true };
    readonly CheckBox _chkRoadRecords = new() { Text = "Clear vanilla road records (2,109 roads in leveldata.level)", Checked = true, AutoSize = true };
    readonly CheckBox _chkTowns = new() { Text = "Clear vanilla town placements (304 towns; in original Kenshi, requires a custom start position or town)", Checked = false, AutoSize = true };
    readonly CheckBox _chkFeatures = new() { Text = "Clear vanilla map features (rocks, wrecks, ruins via empty features.dat)", Checked = true, AutoSize = true };
    readonly CheckBox _chkFog = new() { Text = "Clear vanilla placed fog volumes (empty fogfeatures.dat)", Checked = true, AutoSize = true };
    readonly CheckBox _chkRoads = new() { Text = "Strip road paint from ground overlays (new_overlay.*.png; keeps grass and dirt)", Checked = true, AutoSize = true };
    readonly CheckBox _chkHeightmap = new() { Text = "Replace terrain heightmap (converts input PNG/TIFF to 16385 x 16385 fullmap.tif)", Checked = false, AutoSize = true };
    readonly CheckBox _chkEmptyMod = new() { Text = "Write empty <ModName>.mod file if missing (so the launcher lists the mod)", Checked = true, AutoSize = true };
    readonly Button _btnBrowseHeightmap = new() { Text = "Browse...", Width = 80, Enabled = false };
    readonly Button _btnBuild = new() { Text = "Build World Mod", Height = 34, Width = 160 };
    readonly ProgressBar _progress = new() { Height = 20, Style = ProgressBarStyle.Continuous };
    readonly TextBox _logBox = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f) };
    bool _customOutput;
    bool _building;

    public MainForm()
    {
        Text = "Kenshi World Map Tool";
        ClientSize = new Size(780, 610);
        MinimumSize = new Size(740, 590);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);

        string detected = WorldMapBuilder.DetectKenshiInstall() ?? "";
        _txtKenshi.Text = detected;
        UpdateDefaultOutput();

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 5
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 1. Paths grid
        var paths = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));

        void AddPathRow(int row, string label, TextBox box, Button? btn)
        {
            paths.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            paths.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 5, 0, 0) }, 0, row);
            box.Dock = DockStyle.Fill;
            paths.Controls.Add(box, 1, row);
            if (btn != null)
            {
                btn.Dock = DockStyle.Fill;
                paths.Controls.Add(btn, 2, row);
            }
        }

        var btnKenshi = new Button { Text = "Browse..." };
        btnKenshi.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { Description = "Select your main Kenshi folder (containing data)" };
            if (d.ShowDialog() == DialogResult.OK) { _txtKenshi.Text = d.SelectedPath; UpdateDefaultOutput(); }
        };
        var btnOut = new Button { Text = "Browse..." };
        btnOut.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { Description = "Select output mod folder" };
            if (d.ShowDialog() == DialogResult.OK)
            {
                _customOutput = true;
                _txtOutput.Text = d.SelectedPath;
                string leaf = Path.GetFileName(d.SelectedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(leaf)) _txtModName.Text = leaf;
            }
        };
        _txtModName.TextChanged += (_, _) => { if (!_customOutput) UpdateDefaultOutput(); };
        FormClosing += (_, ev) =>
        {
            if (_building)
            {
                ev.Cancel = true;
                MessageBox.Show(this, "A build is currently running. Wait for it to finish before closing so no file is left half-written.", "Build in progress", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };

        AddPathRow(0, "Kenshi folder:", _txtKenshi, btnKenshi);
        AddPathRow(1, "Mod folder name:", _txtModName, null);
        AddPathRow(2, "Output folder:", _txtOutput, btnOut);
        root.Controls.Add(paths, 0, 0);

        // 2. Options group
        var grp = new GroupBox { Text = "What this build changes (leaves your Kenshi install untouched)", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 6, 10, 8) };
        var optFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        optFlow.Controls.Add(_chkBuildings);
        optFlow.Controls.Add(_chkRoadRecords);
        optFlow.Controls.Add(_chkTowns);
        optFlow.Controls.Add(_chkFeatures);
        optFlow.Controls.Add(_chkFog);
        optFlow.Controls.Add(_chkRoads);
        optFlow.Controls.Add(_chkHeightmap);

        var hmRow = new TableLayoutPanel { Width = 695, Height = 28, ColumnCount = 3, Margin = new Padding(20, 2, 0, 4) };
        hmRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        hmRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        hmRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85));
        hmRow.Controls.Add(new Label { Text = "Heightmap image:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        _txtHeightmap.Dock = DockStyle.Fill;
        _txtHeightmap.Enabled = false;
        hmRow.Controls.Add(_txtHeightmap, 1, 0);
        hmRow.Controls.Add(_btnBrowseHeightmap, 2, 0);
        optFlow.Controls.Add(hmRow);
        optFlow.Controls.Add(_chkEmptyMod);
        grp.Controls.Add(optFlow);
        root.Controls.Add(grp, 0, 1);

        _chkHeightmap.CheckedChanged += (_, _) =>
        {
            _txtHeightmap.Enabled = _chkHeightmap.Checked;
            _btnBrowseHeightmap.Enabled = _chkHeightmap.Checked;
        };
        _btnBrowseHeightmap.Click += (_, _) =>
        {
            using var d = new OpenFileDialog
            {
                Title = "Select 16-bit PNG, 8-bit PNG, or 16-bit grayscale TIFF heightmap",
                Filter = "Heightmap images (*.png;*.tif;*.tiff)|*.png;*.tif;*.tiff|All files (*.*)|*.*"
            };
            if (d.ShowDialog() == DialogResult.OK) _txtHeightmap.Text = d.FileName;
        };

        // 3. Companion browser tool note
        var linkPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(2, 4, 0, 4) };
        linkPanel.Controls.Add(new Label { Text = "For painting biomes (biomemap.png) and weather regions (areasmap.tga), use the companion browser tool:", AutoSize = true, Padding = new Padding(0, 3, 0, 0) });
        var lnkBiome = new LinkLabel { Text = "Kenshi Biome Map Editor", AutoSize = true, Padding = new Padding(0, 3, 0, 0) };
        lnkBiome.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("https://teppum.github.io/kenshi-biome-editor/") { UseShellExecute = true });
        linkPanel.Controls.Add(lnkBiome);
        root.Controls.Add(linkPanel, 0, 2);

        // 4. Action bar + progress
        var actionBar = new TableLayoutPanel { Dock = DockStyle.Top, Height = 40, ColumnCount = 2 };
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _btnBuild.Click += OnBuildClick;
        actionBar.Controls.Add(_btnBuild, 0, 0);
        _progress.Dock = DockStyle.Fill;
        _progress.Margin = new Padding(12, 8, 0, 6);
        actionBar.Controls.Add(_progress, 1, 0);
        root.Controls.Add(actionBar, 0, 3);

        // 5. Log output
        _logBox.Dock = DockStyle.Fill;
        root.Controls.Add(_logBox, 0, 4);

        Controls.Add(root);
    }

    void UpdateDefaultOutput()
    {
        if (!string.IsNullOrWhiteSpace(_txtKenshi.Text) && !string.IsNullOrWhiteSpace(_txtModName.Text))
            _txtOutput.Text = Path.Combine(_txtKenshi.Text.Trim(), "mods", _txtModName.Text.Trim());
    }

    void AppendLog(string line)
    {
        if (InvokeRequired) { BeginInvoke(() => AppendLog(line)); return; }
        _logBox.AppendText(line + Environment.NewLine);
    }

    void SetProgress(int cur, int total)
    {
        if (InvokeRequired) { BeginInvoke(() => SetProgress(cur, total)); return; }
        _progress.Maximum = Math.Max(1, total);
        _progress.Value = Math.Clamp(cur, 0, _progress.Maximum);
    }

    async void OnBuildClick(object? sender, EventArgs e)
    {
        _logBox.Clear();
        _progress.Value = 0;
        _btnBuild.Enabled = false;
        _building = true;

        var opt = new BuildOptions
        {
            KenshiDir = _txtKenshi.Text.Trim(),
            ModName = _txtModName.Text.Trim(),
            OutputDir = _txtOutput.Text.Trim(),
            ClearBuildings = _chkBuildings.Checked,
            ClearRoads = _chkRoadRecords.Checked,
            ClearTowns = _chkTowns.Checked,
            ClearFeatures = _chkFeatures.Checked,
            ClearFogFeatures = _chkFog.Checked,
            StripRoadPaint = _chkRoads.Checked,
            HeightmapInputPath = _chkHeightmap.Checked ? _txtHeightmap.Text.Trim() : null,
            WriteEmptyMod = _chkEmptyMod.Checked,
            WriteReKenshiJson = true
        };

        try
        {
            await Task.Run(() => WorldMapBuilder.Run(opt, AppendLog, SetProgress));
            _progress.Value = _progress.Maximum;
        }
        catch (Exception ex)
        {
            AppendLog("ERROR: " + ex.Message);
            MessageBox.Show(this, ex.Message, "Build failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _building = false;
            _btnBuild.Enabled = true;
        }
    }
}
