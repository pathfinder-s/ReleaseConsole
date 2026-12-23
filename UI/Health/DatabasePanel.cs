namespace PlantUMESReleaseConsole;

internal sealed class DatabasePanel : Panel
{
    private enum Section { Space, Archive, Partitions }

    private readonly ConsolePanel _frame = new() { Dock = DockStyle.Fill };
    private readonly ConsoleButton[] _tabs =
    [
        new("表空间", "HardDrive", ButtonStyle.Tab),
        new("归档与空间", "FolderOpen", ButtonStyle.Tab),
        new("年度分区", "Database", ButtonStyle.Tab)
    ];
    private readonly ConsoleButton _zoom = new("", "Maximize", ButtonStyle.Plain) { AccessibleName = "展开数据库" };
    private readonly HealthGrid _grid = new("数据库检查明细");
    private readonly HealthGrid _details = new("数据库详细属性");
    private readonly Label _message = new() { TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _summary = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolTip _tips = new();
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    private Section _section;
    private DatabaseHealth? _db;
    private HealthThresholds _limits = new();
    private bool _issuesOnly;
    private string _term = "";
    private object? _selection;

    public event Action? Zoom;
    public event Action? LayoutChanged;
    public bool Expanded { get; private set; }

    public DatabasePanel()
    {
        Controls.Add(_frame);
        _frame.Controls.AddRange([.. _tabs, _zoom, _grid, _details, _message, _summary]);
        foreach (var tab in _tabs)
        {
            tab.SetTextSize(13);
            tab.Click += (_, _) =>
            {
                _section = (Section)Array.IndexOf(_tabs, tab);
                _selection = null;
                RefreshTable();
                LayoutChanged?.Invoke();
            };
        }
        _grid.Pick += SelectItem;
        _grid.Inspect += item =>
        {
            SelectItem(item);
            if (!Expanded) Zoom?.Invoke();
        };
        _zoom.Click += (_, _) => Zoom?.Invoke();
        ApplyTheme(_theme);
    }

    public void SetExpanded(bool value)
    {
        Expanded = value;
        _zoom.Glyph = value ? "Minimize" : "Maximize";
        _zoom.AccessibleName = value ? "返回总览" : "展开数据库";
        _tips.SetToolTip(_zoom, _zoom.AccessibleName);
        _zoom.ApplyTheme(_theme);
    }

    public void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        BackColor = theme.Window;
        _frame.ApplyTheme(theme);
        _summary.Font = _message.Font = ConsoleFonts.Ui(12.5f);
        _message.ForeColor = theme.Secondary;
        _grid.ApplyTheme(theme);
        _details.ApplyTheme(theme);
        SetExpanded(Expanded);
        RefreshTable();
    }

    public void Display(DatabaseHealth? db, HealthThresholds limits, string term, bool issuesOnly, string message)
    {
        if (db == null || db != _db) _selection = null;
        _db = db;
        _limits = limits;
        _issuesOnly = issuesOnly;
        if (term != _term && term.Length != 0 && db != null)
        {
            if (db.Partitions.Any(p => Match(p.Table, term)) || db.Maintenance.Any(m => Match(m.Value, term)))
                _section = Section.Partitions;
            else if (db.Tablespaces.Any(t => Match(t.Name, term))) _section = Section.Space;
            else if (db.Archive.Any(a => Match(a.Name + a.Value, term))) _section = Section.Archive;
        }
        _term = term;
        _message.Text = message;
        RefreshTable();
    }

    private static bool Match(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);

    private void RefreshTable()
    {
        _grid.Rows.Clear();
        _details.Rows.Clear();
        _summary.Text = "";
        _summary.ForeColor = _theme.Secondary;
        for (var i = 0; i < _tabs.Length; i++)
        {
            _tabs[i].Selected = (int)_section == i;
            _tabs[i].ApplyTheme(_theme);
        }
        _tabs[0].Text = "表空间";
        _tabs[1].Text = "归档与空间";
        _tabs[2].Text = "年度分区";
        if (_db == null) return;
        var warnings = _db.Tablespaces.Count(t => t.Percent >= _limits.TablespaceWarningPercent);
        var missing = _db.Partitions.Count(p => p.Coverage.Level == HealthLevel.Error);
        if (warnings > 0) _tabs[0].Text += $" · {warnings} 预警";
        if (missing > 0) _tabs[2].Text += $" · 缺 {missing}";
        if (_db.Archive.Any(a => a.Name == "归档模式" && a.Value == "ARCHIVELOG"))
            _tabs[1].Text = "归档 · 已开启";
        else if (_db.Archive.Any(a => a.Name == "归档模式" && a.Value == "NOARCHIVELOG"))
            _tabs[1].Text = "归档 · 未开启";
        _message.Text = "无匹配项";
        switch (_section)
        {
            case Section.Space: ShowTablespaces(_db); break;
            case Section.Archive: ShowArchive(_db); break;
            case Section.Partitions: ShowPartitions(_db); break;
        }
        _tips.SetToolTip(_summary, _summary.Text);
        _grid.ClearSelection();
        if (_grid.Rows.Count > 0 && _section != Section.Archive)
        {
            var row = _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Tag == _selection) ?? _grid.Rows[0];
            row.Selected = true;
            SelectItem(row.Tag!);
        }
        else if (_section == Section.Partitions) ShowMaintenance();
        _details.ClearSelection();
    }

    private void ShowTablespaces(DatabaseHealth db)
    {
        _grid.Headings(("表空间", 148), ("已用 / 已分配", 150), ("占用率", 124), ("自动扩展", 82));
        if (db.TablespaceProblem != null) _message.Text = db.TablespaceProblem;
        foreach (var t in db.Tablespaces.Where(t => Match(t.Name, _term)).OrderByDescending(t => t.Percent))
        {
            var warning = t.Percent >= _limits.TablespaceWarningPercent;
            if (_issuesOnly && !warning) continue;
            var row = _grid.Add(t, t.Name, $"{HealthText.Size(t.Used)} / {HealthText.Size(t.Allocated)}",
                $"{t.Percent:0.0}%", t.AutoExtend);
            _grid.SetMeter(row.Cells[2], t.Percent, warning);
        }
        _summary.Text = $"占用率按当前分配容量计算　预警值 {_limits.TablespaceWarningPercent}%";
    }

    private void ShowArchive(DatabaseHealth db)
    {
        _grid.Headings(("检查项", 138), ("结果", 340));
        foreach (var item in db.Archive)
        {
            var row = _grid.Add(null, item.Name, item.Value);
            if (item.Level >= HealthLevel.Unknown) _grid.Tint(row.Cells[1], item.Level);
        }
        _details.Headings(("位置", 105), ("已用 / 总量", 155), ("占用率", 126), ("剩余", 100));
        foreach (var s in db.Storage)
        {
            var row = _details.Add(null, s.Name, $"{HealthText.Size(s.Used)} / {HealthText.Size(s.Total)}",
                s.Total > 0 ? $"{s.Used / s.Total:P1}" : "—", HealthText.Size(s.Total - s.Used));
            if (s.Total > 0) _details.SetMeter(row.Cells[2], 100 * s.Used / s.Total, false);
        }
        _summary.Text = "恢复区配额和挂载点空间分别计算";
    }

    private void ShowPartitions(DatabaseHealth db)
    {
        _grid.Headings(("分区表", 143), ("末分区", 92), ("上界（不含）", 152), ($"{db.TargetYear} 年", 90));
        if (db.PartitionProblem != null) _message.Text = db.PartitionProblem;
        else if (db.Partitions.Count == 0) _message.Text = "当前用户未使用分区表，跳过年度检查";
        foreach (var p in db.Partitions)
        {
            if (_issuesOnly && p.Coverage.Level == HealthLevel.Normal || !Match(p.Table, _term)) continue;
            var row = _grid.Add(p, p.Table, p.LastPartition, p.UpperBound, p.Coverage.Text);
            _grid.Tint(row.Cells[3], p.Coverage.Level);
        }
        _summary.Text = $"目标上界　{db.TargetYear + 1}0101000000　·　按实际边界判断";
    }

    private void SelectItem(object item)
    {
        _selection = item;
        if (item is TablespaceUsage space)
        {
            _details.Headings(("数据文件", 185), ("已分配", 104), ("上限", 100), ("自动扩展", 87));
            foreach (var file in space.Files)
            {
                var row = _details.Add(null, Path.GetFileName(file.Name), HealthText.Size(file.Bytes),
                    HealthText.Size(file.AutoExtend ? file.MaxBytes : file.Bytes), file.AutoExtend ? "已开启" : "已关闭");
                row.Cells[0].ToolTipText = file.Name;
            }
            _summary.Text = $"{space.Name}　可用 {HealthText.Size(space.Allocated - space.Used)}　扩展上限 {HealthText.Size(space.Limit)}　预警 {_limits.TablespaceWarningPercent}%";
        }
        else if (item is PartitionReading partition)
        {
            ShowMaintenance();
            _summary.Text = $"{partition.Table}　{partition.Key}　{partition.Tablespace}　目标上界 {_db!.TargetYear + 1}0101000000";
        }
        _tips.SetToolTip(_summary, _summary.Text);
        _details.ClearSelection();
    }

    private void ShowMaintenance()
    {
        _details.Headings(("年度维护任务", 132), ("检查结果", 346));
        foreach (var item in _db!.Maintenance)
        {
            var row = _details.Add(null, item.Name, item.Value);
            if (item.Level >= HealthLevel.Unknown) _details.Tint(row.Cells[1], item.Level);
        }
    }

    public void Arrange(int width, int height)
    {
        int Px(int size) => LogicalToDeviceUnits(size);
        var inset = Px(11);
        var inner = width - 2 * inset;
        var x = inset;
        foreach (var tab in _tabs)
        {
            var w = Math.Min(Px(148), (inner - Px(38)) / 3);
            tab.SetBounds(x, 0, w, Px(38));
            x += w;
        }
        _zoom.SetBounds(width - inset - Px(32), Px(3), Px(32), Px(32));
        var top = Px(43);
        var available = height - top - Px(8);
        var side = Expanded && width >= Px(1080);
        var details = _db != null && _details.RowCount > 0;
        var detailHeight = details && !side ? Math.Min(available / 2,
            _details.ColumnHeadersHeight + _details.RowCount * _details.RowTemplate.Height) : 0;
        var tableWidth = details && side ? (inner - inset) / 2 : inner;
        var tableHeight = available - detailHeight - Px(35);
        if (!side && details && _grid.RowCount != 0)
            tableHeight = Math.Min(tableHeight, _grid.ColumnHeadersHeight + _grid.RowCount * _grid.RowTemplate.Height + Px(2));
        _grid.SetBounds(inset, top, tableWidth, tableHeight);
        _grid.Visible = _grid.RowCount > 0;
        _message.Bounds = _grid.Bounds;
        _message.Visible = _grid.RowCount == 0;
        _summary.SetBounds(inset, _grid.Bottom, tableWidth, Px(33));
        _details.Visible = details;
        if (side) _details.SetBounds(_grid.Right + inset, top, tableWidth, available);
        else _details.SetBounds(inset, _summary.Bottom, inner, height - _summary.Bottom - Px(8));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }
}
