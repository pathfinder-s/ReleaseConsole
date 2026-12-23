using System.Text.Json;

namespace PlantUMESReleaseConsole;

// 仅检查本地文件；打开环境菜单不发起数据库或 SSH 连接。
internal sealed record ProfileStatus(int Count, string? Problem)
{
    public static int ServerCount(ReleaseConfig config) =>
        config.Remote.EffectiveServers().Count(s => !string.IsNullOrWhiteSpace(s.Ssh.Host));

    public static string? Check(ReleaseConfig config)
    {
        if (ServerCount(config) == 0) return "待配置服务器";
        if (string.IsNullOrWhiteSpace(config.Database.Host) || string.IsNullOrWhiteSpace(config.Database.Database))
            return "待配置数据库";
        return null;
    }

    public static ProfileStatus Read(ReleaseWorkspace profile)
    {
        if (!File.Exists(profile.ConfigPath)) return new(0, "缺少发版配置");
        if (!File.Exists(profile.DatabaseConfigPath)) return new(0, "缺少数据库配置");
        try
        {
            var config = profile.LoadConfig();
            return new(ServerCount(config), Check(config));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(0, "配置读取失败");
        }
    }
}

internal sealed class ProfileManagerForm : Form
{
    private readonly ReleaseProfileStore _store;
    private readonly ConsoleTheme _theme;
    private readonly string? _active;
    private readonly DataGridView _grid = new();
    private readonly Button _edit;
    private readonly Button _open;
    private readonly Button _switch;

    public event Action<ReleaseWorkspace>? ProfileSaved;
    public ReleaseWorkspace? Selection => _grid.CurrentRow?.Tag as ReleaseWorkspace;

    public ProfileManagerForm(ConsoleTheme theme, ReleaseProfileStore store, string? active, Action<string> openPath)
    {
        _store = store;
        _theme = theme;
        _active = active;
        SuspendLayout();
        ReleaseDialogUi.Configure(this, theme, "管理环境", new Size(632, 280), new Size(580, 250));
        SetupGrid();
        var add = ReleaseDialogUi.Button("新增环境", theme);
        _edit = ReleaseDialogUi.Button("编辑", theme);
        _open = ReleaseDialogUi.Button("打开目录", theme);
        _switch = ReleaseDialogUi.Button("切换", theme, primary: true);
        _switch.DialogResult = DialogResult.OK;

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 60,
            Padding = new Padding(4, 13, 4, 0),
            WrapContents = false
        };
        var reload = ReleaseDialogUi.Button("刷新", theme);
        actions.Controls.AddRange([add, _edit, _open, reload, _switch]);
        Controls.Add(_grid);
        Controls.Add(actions);
        add.Click += (_, _) => EditProfile(null);
        _edit.Click += (_, _) => EditProfile(Selection);
        _open.Click += (_, _) =>
        {
            if (Selection is { } selected)
                openPath(Directory.Exists(selected.ConfigDirectory) ? selected.ConfigDirectory : _store.ConfigDirectory);
        };
        reload.Click += (_, _) => Reload(Selection?.ProfileId);
        _grid.CurrentCellChanged += (_, _) => UpdateButtons();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) _switch.PerformClick(); };
        Load += (_, _) => Reload(_active);
        ResumeLayout();
    }

    private void SetupGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        _grid.RowHeadersVisible = false;
        _grid.AllowUserToAddRows = _grid.AllowUserToDeleteRows = _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.BorderStyle = BorderStyle.None;
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _grid.BackgroundColor = _theme.Layer;
        _grid.GridColor = _theme.Stroke;
        _grid.EnableHeadersVisualStyles = false;
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = _theme.Layer,
            ForeColor = _theme.Text,
            SelectionBackColor = _theme.Selected,
            SelectionForeColor = _theme.Text,
            Padding = new Padding(10, 8, 2, 8),
            WrapMode = DataGridViewTriState.False
        };
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle(_grid.DefaultCellStyle)
        {
            BackColor = _theme.Control,
            ForeColor = _theme.Secondary
        };
        foreach (var title in new[] { "环境名称", "标识", "类型", "服务器", "状态" })
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                FillWeight = title is "环境名称" or "状态" ? 135 : 90
            });
    }

    private void Reload(string? selected)
    {
        _grid.Rows.Clear();
        try
        {
            foreach (var profile in _store.ListProfiles().OrderByDescending(p => p.ProfileId == _active))
            {
                var status = ProfileStatus.Read(profile);
                var state = status.Problem ?? (profile.ProfileId == _active ? "已激活" : "可切换");
                var index = _grid.Rows.Add(profile.DisplayName, profile.ProfileId.ToUpperInvariant(),
                    profile.Type.ToString(), $"{status.Count} 台", state);
                var row = _grid.Rows[index];
                row.Tag = profile;
                row.Cells[4].Tag = status;
                row.Cells[2].Style.ForeColor = row.Cells[2].Style.SelectionForeColor = _theme.ProfileColor(profile.Type);
                var color = status.Problem != null ? _theme.Warning : profile.ProfileId == _active ? _theme.Accent : _theme.Secondary;
                row.Cells[4].Style.ForeColor = row.Cells[4].Style.SelectionForeColor = color;
                if (profile.ProfileId == selected) _grid.CurrentCell = row.Cells[0];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            MessageBox.Show(this, "无法读取环境清单，请检查 Config/profiles.json。", Text);
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _edit.Enabled = _open.Enabled = Selection != null;
        _switch.Enabled = Selection != null && Selection.ProfileId != _active &&
            _grid.CurrentRow?.Cells[4].Tag is ProfileStatus { Problem: null };
        if (_switch is ConsoleButton button)
        {
            button.Selected = button.Enabled;
            button.ApplyTheme(_theme);
        }
    }

    private void EditProfile(ReleaseWorkspace? profile)
    {
        using var editor = new ProfileEditorForm(_theme, _store, profile);
        if (editor.ShowDialog(this) != DialogResult.OK || editor.Saved == null) return;
        ProfileSaved?.Invoke(editor.Saved);
        Reload(editor.Saved.ProfileId);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        Close();
        return true;
    }
}
