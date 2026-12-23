namespace PlantUMESReleaseConsole;

internal sealed class HealthGroupPanel : Panel
{
    private readonly ConsoleButton _title;
    private readonly Label _source = new() { TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly ConsoleButton _check = new("检查本组", "RefreshCw", ButtonStyle.Plain);
    private readonly HealthGrid _grid;
    private readonly Label _empty = new() { TextAlign = ContentAlignment.MiddleLeft };
    private readonly HealthGroup _group;
    private readonly ConsolePanel _frame = new() { Dock = DockStyle.Fill };
    private bool _collapsed;
    private int _count;

    public event Action? Resized;
    public event Action<HealthTarget>? Pick;
    public event Action<HealthTarget>? Inspect;
    public event Action? Check;

    public HealthGroupPanel(HealthGroup group)
    {
        _group = group;
        var icon = group switch
        {
            HealthGroup.Admin => "LockKeyhole",
            HealthGroup.RavenCast => "Cable",
            HealthGroup.DB => "Database",
            _ => "Server"
        };
        _title = new ConsoleButton(group.ToString(), icon, ButtonStyle.Plain);
        _title.SetTextSize(14);
        _check.SetTextSize(12.5f);
        _check.AccessibleName = $"检查 {group}";
        _title.Click += (_, _) =>
        {
            _collapsed = !_collapsed;
            UpdateCaption();
            Resized?.Invoke();
        };
        _check.Click += (_, _) => Check?.Invoke();
        _grid = new HealthGrid($"{group} 节点");
        _grid.Pick += item => Pick?.Invoke((HealthTarget)item);
        _grid.Inspect += item => Inspect?.Invoke((HealthTarget)item);
        _frame.Controls.AddRange([_title, _source, _check, _grid, _empty]);
        Controls.Add(_frame);
        ApplyTheme(ConsoleTheme.Dark);
    }

    public bool Collapsed => _collapsed;
    public void Expand() => _collapsed = false;
    public void EnableCheck(bool available) => _check.Enabled = available && _count != 0;

    public void ApplyTheme(ConsoleTheme theme)
    {
        BackColor = theme.Window;
        _frame.ApplyTheme(theme);
        _source.Font = ConsoleFonts.Ui(12.5f);
        _source.ForeColor = _empty.ForeColor = theme.Secondary;
        _empty.Font = ConsoleFonts.Ui(13);
        _title.Tint = theme.Accent;
        _check.Tint = theme.Secondary;
        _title.ApplyTheme(theme);
        _check.ApplyTheme(theme);
        _grid.ApplyTheme(theme);
        if (_group is HealthGroup.Admin or HealthGroup.RavenCast)
            _grid.Headings(("名称", 99), ("IP", 117), ("SSH", 75), ("服务", 146), ("状态", 85), ("授权到期日", 108), ("剩余天数", 87));
        else
            _grid.Headings(("名称", 112), ("IP", 120), ("SSH", 80), ("服务", 136), ("状态", 90));
    }

    public void Display(HealthTarget[] shown, int count, string source, HealthThresholds limits,
        IReadOnlyDictionary<HealthTarget, HealthResult> results, IReadOnlySet<HealthTarget> pending, HealthTarget? selected)
    {
        _count = count;
        _source.Text = source;
        UpdateCaption();
        var scroll = _grid.FirstDisplayedScrollingRowIndex;
        _grid.Rows.Clear();
        foreach (var node in shown)
        {
            results.TryGetValue(node, out var result);
            var running = pending.Contains(node);
            var ssh = result?.Ssh ?? (node.Ssh == null ? HealthReading.Skipped : HealthReading.Pending);
            var status = result?.State ?? HealthReading.Pending;
            var row = _grid.Add(node, node.Name, node.Host, running ? "…" : ssh.Text, node.Service,
                running ? "检查中" : status.Text);
            _grid.Tint(row.Cells[2], ssh.Level);
            _grid.Tint(row.Cells[4], status.Level);
            if (node.HasLicense)
            {
                var lic = result?.License;
                row.Cells[5].Value = lic?.Expiry?.ToString("yyyy-MM-dd") ?? lic?.Problem ?? "—";
                row.Cells[6].Value = HealthText.Days(lic);
                if (lic != null) _grid.Tint(row.Cells[6], lic.Level(limits.LicenseWarningDays));
            }
            row.Cells[0].ToolTipText = "双击或按 Enter 查看详情";
        }
        _grid.ClearSelection();
        foreach (DataGridViewRow row in _grid.Rows)
            if (Equals(row.Tag, selected)) row.Selected = true;
        if (scroll > 0 && scroll < _grid.RowCount) _grid.FirstDisplayedScrollingRowIndex = scroll;
        _empty.Text = count == 0 ? $"未配置 {_group}" : "无匹配节点";
    }

    public void ClearSelection() => _grid.ClearSelection();

    private void UpdateCaption() => _title.Text = $"{_group}   {_count} 台  {(_collapsed ? "›" : "⌄")}";

    public int Arrange(int width, int maxRows)
    {
        int Px(int size) => LogicalToDeviceUnits(size);
        var title = Px(37);
        var inset = Px(11);
        var tableHeight = _grid.RowCount == 0 ? Px(30) : _grid.ColumnHeadersHeight +
            Math.Min(maxRows, _grid.RowCount) * _grid.RowTemplate.Height;
        _title.SetBounds(Px(3), 1, Px(_group == HealthGroup.RavenCast ? 181 : 150), title - 2);
        _check.SetBounds(width - Px(112), 1, Px(105), title - 2);
        _source.SetBounds(_title.Right, 0, Math.Max(0, _check.Left - _title.Right), title);
        _grid.SetBounds(inset, title, width - inset * 2, tableHeight);
        _empty.Bounds = _grid.Bounds;
        _grid.Visible = !_collapsed && _grid.RowCount > 0;
        _empty.Visible = !_collapsed && _grid.RowCount == 0;
        return title + (_collapsed ? 0 : tableHeight + Px(9));
    }
}
