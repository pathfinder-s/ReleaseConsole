namespace PlantUMESReleaseConsole;

internal sealed partial class ConfigurationSheet : UserControl
{
    private readonly ConsoleTextField _search = new("搜索配置", search: true);
    private readonly System.Windows.Forms.Timer _filterTimer = new() { Interval = 160 };
    private readonly Panel _viewport = new() { AutoScroll = true, Dock = DockStyle.Fill };
    private readonly Label _directory = new() { AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _readOnly = new() { Text = "只读", TextAlign = ContentAlignment.MiddleLeft };
    private Font _body = ConsoleFonts.Ui(13);
    private Font _heading = ConsoleFonts.Ui(14, bold: true);
    private float _valueSize = 13;
    private readonly HashSet<string> _expanded = new();
    private readonly Panel _tools = new() { Dock = DockStyle.Top };
    private readonly PictureBox _folder = new() { SizeMode = PictureBoxSizeMode.CenterImage };
    private readonly PictureBox _lock = new() { SizeMode = PictureBoxSizeMode.CenterImage };
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    private SheetValues? _values;
    private string _term = string.Empty;
    private bool _twoColumns;
    private bool _compact;

    public ConfigurationSheet()
    {
        AutoScaleMode = AutoScaleMode.None;
        Font = ConsoleFonts.Ui(13.5f);
        _readOnly.Font = ConsoleFonts.Ui(13);
        _search.Input.AccessibleName = "搜索配置";
        // 输入期间合并连续按键，避免为每个字符重建整张配置表。
        _filterTimer.Tick += (_, _) => RefreshContent();
        _search.Input.TextChanged += (_, _) =>
        {
            _filterTimer.Stop();
            _term = _search.Input.Text.Trim();
            if (_term.Length == 0) RefreshContent();
            else _filterTimer.Start();
        };
        _search.Input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape) return;
            _search.Input.Clear();
            e.SuppressKeyPress = true;
        };
        _tools.Controls.AddRange([_search, _folder, _directory, _lock, _readOnly]);
        _tools.TabIndex = 0;
        _viewport.TabIndex = 1;
        Controls.AddRange([_viewport, _tools]);
        SizeChanged += (_, _) => UpdateLayout();
        DpiChangedAfterParent += (_, _) => ApplyTheme(_theme);
        ApplyTheme(_theme);
    }

    public void Bind(ReleaseConfig config, ReleaseWorkspace workspace)
    {
        SetValues(new SheetValues(config, workspace));
    }

    public void Clear()
    {
        SetValues(null);
    }

    private void SetValues(SheetValues? values)
    {
        _values = values;
        _directory.Text = values?.ConfigDirectory ?? string.Empty;
        _directory.Font = CodeFont(_directory.Text, 13);
        _expanded.Clear();
        if (_search.Input.TextLength != 0) _search.Input.Clear();
        else RefreshContent();
    }

    public void FocusSearch()
    {
        _search.Input.Focus();
        _search.Input.SelectAll();
    }

    public void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        BackColor = theme.Window;
        ForeColor = theme.Text;
        _directory.ForeColor = _readOnly.ForeColor = theme.Secondary;
        _folder.Image?.Dispose();
        _lock.Image?.Dispose();
        _folder.Image = ConsoleIcons.Create("FolderOpen", theme.Secondary, Px(16));
        _lock.Image = ConsoleIcons.Create("LockKeyhole", theme.Secondary, Px(14));
        _search.ApplyTheme(theme);
        UpdateLayout(force: true);
    }

    private int Px(int value) => LogicalToDeviceUnits(value);
    private int RowHeight => Px(_compact ? 25 : 31);

    private void UpdateLayout(bool force = false)
    {
        _tools.Height = Px(41);
        var height = Px(30);
        var searchWidth = Math.Clamp(ClientSize.Width / 6, Px(180), Px(320));
        _search.SetBounds(ClientSize.Width - searchWidth, 0, searchWidth, height);
        _readOnly.SetBounds(_search.Left - Px(45), 0, Px(40), height);
        _lock.SetBounds(_readOnly.Left - Px(24), 0, Px(20), height);
        _folder.SetBounds(0, 0, Px(20), height);
        _directory.SetBounds(Px(25), 0, Math.Max(0, _lock.Left - Px(38)), height);

        var twoColumns = ClientSize.Width >= Px(1130);
        var wide = ClientSize.Width >= Px(1600);
        var compact = ClientSize.Height < Px(785);
        var valueSize = wide ? 14 : ClientSize.Width <= Px(1370) ? 12.5f : 13;
        if (!force && _twoColumns == twoColumns && _compact == compact && _valueSize == valueSize) return;
        _twoColumns = twoColumns;
        _compact = compact;
        _body = ConsoleFonts.Ui(wide ? 14 : 13);
        _heading = ConsoleFonts.Ui(wide ? 15 : 14, bold: true);
        _valueSize = valueSize;
        RefreshContent(keepPosition: true);
    }

    private void RefreshContent(bool keepPosition = false)
    {
        _filterTimer.Stop();
        var offset = keepPosition ? -_viewport.AutoScrollPosition.Y : 0;
        _viewport.SuspendLayout();
        try
        {
            _viewport.AutoScrollPosition = Point.Empty;
            if (_viewport.Controls.Count > 0) _viewport.Controls[0].Dispose();
            var content = _values == null ? Message("尚未加载配置") : CreateContent(_values);
            content.Dock = DockStyle.Top;
            _viewport.Controls.Add(content);
        }
        finally
        {
            _viewport.ResumeLayout(true);
        }
        _viewport.AutoScrollPosition = new Point(0, offset);
    }

    private bool Matches(string text) => text.Contains(_term, StringComparison.OrdinalIgnoreCase);

    private bool MatchesField(Field field)
    {
        return Matches(field.Name) || Matches(field.Value) || field.Files?.Any(Matches) == true;
    }

    private Control CreateContent(SheetValues values)
    {
        var database = DatabaseBand(values.Database);
        var left = Sections(
            ServerTable(values.Servers, values.ServerSource),
            Fields("发布参数", "Package", values.Deployment, timeouts: values.Timeouts),
            Fields("本地目录", "HardDrive", values.Directories));
        var right = Sections(
            Fields("本地构建", "Hammer", values.Build, "release.config"),
            Fields("版本与文件", "FileCode", values.Version));

        Control? details;
        if (_twoColumns && left != null && right != null)
        {
            var columns = Table(48, 52);
            columns.BackColor = _theme.Stroke;
            right.Margin = new Padding(1, 0, 0, 0);
            AddRow(columns, Math.Max(left.Height, right.Height), left, right);
            details = columns;
        }
        else
        {
            details = Sections(left, right);
        }

        if (details == null) return database == null ? Message("未找到匹配的配置项") : Framed(database);
        if (database == null) return Framed(details);
        return Stack(Framed(database), new Panel { Height = Px(10), BackColor = _theme.Window }, Framed(details));
    }

    private ConsolePanel Framed(Control content)
    {
        var frame = new ConsolePanel { Margin = Padding.Empty, Padding = new Padding(1), Height = content.Height + 2 };
        frame.ApplyTheme(_theme);
        content.Dock = DockStyle.Fill;
        content.ResumeLayout();
        frame.Controls.Add(content);
        return frame;
    }

    private Control? DatabaseBand(Field[] fields)
    {
        if (!Matches("数据库 database.config") && !fields.Any(MatchesField)) return null;
        var table = Table(17, 26, 13, 23, 21);
        table.BackColor = _theme.StrongStroke;
        AddRow(table, Px(21), fields.Select(f => Cell(f.Name, secondary: true)).ToArray());
        var size = _compact ? 15 : 16;
        AddRow(table, Px(25), fields.Select(f => Cell(f.Value, System.Text.Ascii.IsValid(f.Value)
            ? ConsoleFonts.Latin(size, semibold: true) : ConsoleFonts.Ui(size, bold: true))).ToArray());
        foreach (Control cell in table.Controls)
        {
            if (table.GetColumn(cell) == 0) continue;
            cell.Margin = new Padding(1, 0, 0, 0);
            cell.Padding = new Padding(Px(12), 0, 0, 0);
        }
        return Section("数据库", "Database", "database.config", table);
    }

    private Control? ServerTable(string[][] servers, string source)
    {
        string[] headings = ["服务器", "主机地址", "SSH 端口", "服务名", "部署目录"];
        var showAll = Matches("发布服务器 release.config") || Matches(source) || headings.Any(Matches);
        var rows = showAll ? servers : servers.Where(row => row.Any(Matches)).ToArray();
        if (rows.Length == 0 && !showAll) return null;

        var table = Table(18, 21, 13, 17, 31);
        table.BackColor = _theme.Stroke;
        AddRow(table, Px(27), headings.Select(title => Cell(title, secondary: true, background: _theme.Control)).ToArray());
        if (servers.Length == 0)
        {
            var empty = Cell("未配置服务器", secondary: true);
            empty.Height = RowHeight;
            AddSpanningRow(table, empty);
        }
        foreach (var row in rows)
        {
            var cells = row.Select(value => Cell(value, CodeFont(value, _valueSize))).ToArray();
            foreach (var cell in cells) cell.Margin = new Padding(0, 0, 0, 1);
            AddRow(table, RowHeight + Px(1), cells);
        }
        var count = servers.Length == rows.Length ? $"{rows.Length} 台" : $"{rows.Length} / {servers.Length} 台";
        return Section($"发布服务器   {count}", "Server", source, table);
    }

    private Control? Fields(string title, string icon, Field[] fields, string source = "", Field[]? timeouts = null)
    {
        var showAll = Matches(title) || Matches(source);
        var visible = fields.Where(f => showAll || MatchesField(f)).ToArray();
        var times = timeouts?.Where(f => showAll || MatchesField(f)).ToArray() ?? [];
        if (visible.Length == 0 && times.Length == 0) return null;

        var table = Table(20, 80);
        foreach (var field in visible)
        {
            if (field.Files == null)
            {
                AddRow(table, RowHeight, Cell(field.Name, secondary: true), Cell(field.Value, CodeFont(field.Value, _valueSize)));
            }
            else
            {
                AddFileList(table, field.Name, field.Files);
            }
        }

        if (times.Length > 0)
        {
            var waits = Table(20, 30, 20, 30);
            foreach (var pair in times.Chunk(2))
            {
                AddRow(waits, RowHeight, pair.SelectMany(f => new[] { Cell(f.Name, secondary: true), Cell(f.Value) }).ToArray());
            }
            AddSpanningRow(table, waits);
        }
        return Section(title, icon, source, table);
    }

    private void AddFileList(TableLayoutPanel table, string name, string[] files)
    {
        var matching = _term != string.Empty && !Matches(name) && files.Any(Matches);
        if (matching)
        {
            var matches = files.Where(Matches).ToArray();
            AddRow(table, RowHeight, Cell(name, secondary: true), Cell($"匹配 {matches.Length} / {files.Length} 项"));
            AddFiles(table, matches);
            return;
        }
        var open = _expanded.Contains(name);
        var button = new Button
        {
            Text = $"  {(open ? "收起" : "查看清单")}  ({files.Length})",
            AccessibleName = name,
            UseMnemonic = false,
            TextImageRelation = TextImageRelation.ImageBeforeText,
            TextAlign = ContentAlignment.MiddleLeft,
            ImageAlign = ContentAlignment.MiddleLeft,
            Image = ConsoleIcons.Create(open ? "ChevronDown" : "ChevronRight", _theme.Accent, Px(15)),
            FlatStyle = FlatStyle.Flat,
            ForeColor = _theme.Accent,
            Cursor = Cursors.Hand,
            Margin = Padding.Empty,
            Dock = DockStyle.Fill
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = _theme.Hover;
        button.Disposed += (_, _) => button.Image?.Dispose();
        button.Click += (_, _) =>
        {
            if (!_expanded.Remove(name)) _expanded.Add(name);
            RefreshContent(keepPosition: true);
        };
        AddRow(table, RowHeight, Cell(name, secondary: true), button);
        if (open) AddFiles(table, files);
    }

    private void AddFiles(TableLayoutPanel table, string[] files)
    {
        var list = Table(50, 50);
        list.BackColor = _theme.Control;
        foreach (var pair in files.Chunk(2))
        {
            AddRow(list, Px(24), pair.Select(file => Cell(file, CodeFont(file, 13), background: _theme.Control)).ToArray());
        }
        AddSpanningRow(table, list);
    }

    private Control Section(string name, string icon, string source, Control body)
    {
        var title = Table(0, 55, 45);
        title.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, Px(25));
        var symbol = Cell(string.Empty);
        symbol.Image = ConsoleIcons.Create(icon, _theme.Accent, Px(17));
        symbol.ImageAlign = ContentAlignment.MiddleLeft;
        symbol.Disposed += (_, _) => symbol.Image?.Dispose();
        var origin = Cell(source, CodeFont(source, 12), secondary: true);
        origin.TextAlign = ContentAlignment.MiddleRight;
        AddRow(title, Px(_compact ? 34 : 42), symbol, Cell(name, _heading), origin);
        var block = Stack(title, body);
        block.Padding = new Padding(Px(14), 0, Px(14), Px(_compact ? 5 : 10));
        block.Height += block.Padding.Vertical;
        return block;
    }

    private TableLayoutPanel Table(params int[] percentages)
    {
        var table = new TableLayoutPanel
        {
            ColumnCount = percentages.Length,
            BackColor = _theme.Layer,
            Margin = Padding.Empty,
            Height = 0
        };
        table.SuspendLayout();
        foreach (var percent in percentages) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, percent));
        return table;
    }

    private static void AddRow(TableLayoutPanel table, int height, params Control[] cells)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i].Dock = DockStyle.Fill;
            table.Controls.Add(cells[i], i, row);
        }
        table.Height += height;
    }

    private static void AddSpanningRow(TableLayoutPanel table, Control content)
    {
        AddRow(table, content.Height, content);
        table.SetColumnSpan(content, table.ColumnCount);
        content.ResumeLayout();
    }

    private Panel? Sections(params Control?[] groups)
    {
        var items = new List<Control>();
        foreach (var group in groups)
        {
            if (group == null) continue;
            if (items.Count > 0) items.Add(new Panel { BackColor = _theme.StrongStroke, Height = 1 });
            items.Add(group);
        }
        return items.Count == 0 ? null : Stack(items.ToArray());
    }

    private Panel Stack(params Control[] sections)
    {
        var stack = new Panel { BackColor = _theme.Layer, Margin = Padding.Empty, Height = 0 };
        stack.SuspendLayout();
        foreach (var section in sections.Reverse())
        {
            stack.Height += section.Height;
            section.Dock = DockStyle.Top;
            stack.Controls.Add(section);
            section.ResumeLayout();
        }
        stack.ResumeLayout();
        return stack;
    }

    private static Font CodeFont(string value, float pixels) =>
        System.Text.Ascii.IsValid(value) ? ConsoleFonts.Mono(pixels) : ConsoleFonts.Ui(pixels);

    private Label Cell(string text, Font? font = null, bool secondary = false, Color? background = null)
    {
        return new Label
        {
            Text = text,
            Font = font ?? _body,
            AutoEllipsis = true,
            UseMnemonic = false,
            ForeColor = secondary ? _theme.Secondary : _theme.Text,
            BackColor = background ?? _theme.Layer,
            Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft
        };
    }

    private Label Message(string text)
    {
        var label = Cell(text, secondary: true);
        label.Height = Px(90);
        label.TextAlign = ContentAlignment.MiddleCenter;
        return label;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _filterTimer.Dispose();
            _folder.Image?.Dispose();
            _lock.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
