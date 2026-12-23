namespace PlantUMESReleaseConsole;

internal sealed partial class ExecutionLogView : ConsolePanel
{
    private readonly ConsoleButton[] _tabs =
    {
        new("总览", "", ButtonStyle.Tab),
        new("前端编译", "", ButtonStyle.Tab),
        new("后端编译", "", ButtonStyle.Tab)
    };
    private readonly ConsoleTextField _search = new("搜索日志", search: true);
    private readonly ConsoleButton _follow = new("自动滚动", "Check", ButtonStyle.Plain);
    private readonly ConsoleButton _copy = new("复制", "Copy", ButtonStyle.Plain);
    private readonly ConsoleButton _clear = new("清空", "Trash2", ButtonStyle.Plain);
    private readonly Label _heading = new()
    {
        Text = "执行日志",
        TextAlign = ContentAlignment.MiddleRight,
        ImageAlign = ContentAlignment.MiddleLeft,
        Font = ConsoleFonts.Ui(14, bold: true)
    };
    private readonly LogListBox _rows = new()
    {
        BackColor = ConsoleTheme.Dark.Layer,
        ForeColor = ConsoleTheme.Dark.Text,
        DrawMode = DrawMode.OwnerDrawVariable,
        BorderStyle = BorderStyle.None,
        IntegralHeight = false,
        Font = ConsoleFonts.Mono(),
        SelectionMode = SelectionMode.MultiExtended,
        HorizontalScrollbar = true,
        AccessibleName = "执行日志"
    };
    // 分开保留三个页签的历史，编译输出再多也不会挤掉总览的阶段和错误信息。
    private readonly Dictionary<LogChannel, List<LogEntry>> _history =
        Enum.GetValues<LogChannel>().ToDictionary(channel => channel, _ => new List<LogEntry>());
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    private bool _following = true;
    private string _term = string.Empty;
    private LogChannel _channel;
    private const int MaxRows = 30000;
    private const int RowHeight = 20;
    private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private readonly Font _chinese = ConsoleFonts.Ui(ConsoleFonts.LogSize);
    private readonly Dictionary<string, TextRun[]> _layouts = new();
    private int _processedRows;
    private int _monoWidth;
    private int _chineseWidth;
    private int _horizontalExtent;
    public bool HasPendingRows => _processedRows < _history[_channel].Count;

    public ExecutionLogView()
    {
        Controls.AddRange(_tabs);
        Controls.AddRange(new Control[] { _heading, _search, _follow, _copy, _clear, _rows });
        foreach (var tab in _tabs) tab.Click += (_, _) => SelectChannel((LogChannel)Array.IndexOf(_tabs, tab));
        _rows.DrawItem += DrawEntry;
        _rows.MeasureItem += MeasureEntry;
        DpiChangedAfterParent += (_, _) =>
        {
            _rows.ItemHeight = Px(RowHeight);
            ClearLogIcons();
            _layouts.Clear();
            _monoWidth = 0;
            if (_channel == LogChannel.Summary)
            {
                Refilter();
                return;
            }
            _horizontalExtent = 0;
            foreach (LogEntry entry in _rows.Items) UpdateExtent(entry);
            _rows.HorizontalExtent = _horizontalExtent;
            ScrollToEnd();
        };
        _rows.MouseWheel += (_, e) => { if (e.Delta > 0) SetFollowing(false); };
        _rows.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.PageUp or Keys.Home or Keys.Up) SetFollowing(false);
            if (e.Control && e.KeyCode == Keys.C) CopyLines();
            if (e.KeyCode == Keys.Escape) _rows.ClearSelected();
        };
        _search.Input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape) return;
            _search.Input.Clear();
            e.SuppressKeyPress = true;
        };
        _search.Input.TextChanged += (_, _) =>
        {
            _term = _search.Input.Text.Trim();
            Refilter();
        };
        _follow.Click += (_, _) => SetFollowing(!_following);
        _copy.Click += (_, _) => CopyLines();
        _clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "清空当前环境的日志显示？磁盘日志会保留。", "清空日志",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                Reset();
        };
        _tabs[0].Selected = true;
    }

    public void SetTextSizes(float tabSize, float toolSize)
    {
        foreach (var tab in _tabs) tab.SetTextSize(tabSize);
        _follow.SetTextSize(toolSize);
        _copy.SetTextSize(toolSize);
        _clear.SetTextSize(toolSize);
        _search.Input.Font = ConsoleFonts.Ui(toolSize);
    }

    public void FocusSearch()
    {
        _search.Input.Focus();
        _search.Input.SelectAll();
    }

    public void Reset()
    {
        foreach (var entries in _history.Values) entries.Clear();
        _layouts.Clear();
        _processedRows = 0;
        ShowOverview();
        Refilter();
    }

    public void ShowOverview()
    {
        _search.Input.Clear();
        if (_channel != LogChannel.Summary) SelectChannel(LogChannel.Summary);
        SetFollowing(true);
    }

    public void SetProgressActive(bool active) => _clear.Enabled = !active;

    public void RefreshStep(LogEntry? current = null)
    {
        if (_channel != LogChannel.Summary) return;
        if (_term.Length > 0) Refilter();
        else
        {
            if (current != null)
            {
                UpdateExtent(current);
                if (_rows.HorizontalExtent != _horizontalExtent) _rows.HorizontalExtent = _horizontalExtent;
            }
            _rows.Invalidate();
        }
    }

    public void Append(IEnumerable<LogEntry> batch)
    {
        var current = _history[_channel];
        foreach (var entry in batch)
        {
            _history[entry.Channel].Add(entry);
        }
        foreach (var entries in _history.Values)
        {
            if (entries.Count <= MaxRows) continue;
            entries.RemoveRange(0, entries.Count - MaxRows * 2 / 3);
            if (entries == current) Refilter();
        }

        // 只对正在跟随的编译页分帧显示，总览和错误不等编译明细滚完。
        var pending = current.Count - _processedRows;
        if (pending == 0) return;
        var count = _following && _channel != LogChannel.Summary && _term.Length == 0
            ? Math.Min(80, (pending + 7) / 8) : pending;
        UpdateRows(_processedRows + count);
    }

    private void SelectChannel(LogChannel channel)
    {
        _channel = channel;
        for (var i = 0; i < _tabs.Length; i++)
        {
            _tabs[i].Selected = (int)channel == i;
            _tabs[i].ApplyTheme(_theme);
        }
        Refilter();
    }

    private bool Matches(LogEntry entry)
    {
        return _term.Length == 0 || entry.ToString().Contains(_term, StringComparison.OrdinalIgnoreCase);
    }

    private void Refilter()
    {
        _rows.BeginUpdate();
        try
        {
            _rows.Items.Clear();
            // 只有总览的大步骤需要额外间距。高频的编译输出继续使用固定行高。
            _rows.DrawMode = _channel == LogChannel.Summary ? DrawMode.OwnerDrawVariable : DrawMode.OwnerDrawFixed;
            _horizontalExtent = 0;
            _processedRows = 0;
            UpdateRows(_history[_channel].Count);
        }
        finally
        {
            _rows.EndUpdate();
        }
    }

    private void UpdateRows(int end)
    {
        // 追加时保持原生列表可绘制，只滚动新增行。BeginUpdate/EndUpdate 会重绘整个可见区域。
        var entries = _history[_channel];
        var previous = _rows.Items.Count - 1;
        while (_processedRows < end)
        {
            var entry = entries[_processedRows++];
            if (!Matches(entry)) continue;
            _rows.Items.Add(entry);
            UpdateExtent(entry);
        }
        if (_rows.HorizontalExtent != _horizontalExtent) _rows.HorizontalExtent = _horizontalExtent;
        ScrollToEnd();
        // 新明细接上上一行的折线，重绘旧末尾即可。
        if (_channel == LogChannel.Summary && previous >= 0 && previous + 1 < _rows.Items.Count)
            _rows.Invalidate(_rows.GetItemRectangle(previous));
    }

    private void UpdateExtent(LogEntry entry)
    {
        // 先用字宽估算横向范围，避免切换页签时对几千行逐段调用 GDI。
        if (_monoWidth == 0)
        {
            _monoWidth = TextRenderer.MeasureText("0", _rows.Font, Size.Empty, TextFlags).Width;
            _chineseWidth = TextRenderer.MeasureText("汉", _chinese, Size.Empty, TextFlags).Width;
        }
        var width = MessageLeft(entry) + Px(18);
        foreach (var c in entry.DisplayMessage) width += char.IsAscii(c) ? _monoWidth : _chineseWidth;
        if (width > _horizontalExtent) _horizontalExtent = width;
    }

    private readonly record struct TextRun(int Start, int Length, int Width, Font Font);

    // 只为可见行精确测量中英文分段，复用滚动时仍然可见的行。
    private TextRun[] LayoutMessage(string message)
    {
        if (_layouts.TryGetValue(message, out var layout)) return layout;
        var runs = new List<TextRun>();
        var text = message.AsSpan();
        while (!text.IsEmpty)
        {
            var ascii = char.IsAscii(text[0]);
            var end = ascii ? text.IndexOfAnyExceptInRange('\0', '\x7f') : text.IndexOfAnyInRange('\0', '\x7f');
            if (end < 0) end = text.Length;
            var run = text[..end];
            var font = ascii ? _rows.Font : _chinese;
            var size = TextRenderer.MeasureText(run, font, Size.Empty, TextFlags);
            runs.Add(new TextRun(message.Length - text.Length, end, size.Width, font));
            text = text[end..];
        }
        if (_layouts.Count >= 512) _layouts.Clear();
        return _layouts[message] = runs.ToArray();
    }

    private void CopyLines()
    {
        if (HasPendingRows) UpdateRows(_history[_channel].Count);
        var rows = _rows.SelectedItems.Count > 0
            ? _rows.SelectedItems.Cast<LogEntry>() : _rows.Items.Cast<LogEntry>();
        var text = string.Join(Environment.NewLine, rows);
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(this, "剪贴板正被占用，请稍后重试。", "复制日志");
        }
    }

    private void SetFollowing(bool follow)
    {
        _following = follow;
        _follow.Glyph = follow ? "Check" : "Square";
        _follow.Tint = follow ? _theme.Accent : _theme.Muted;
        _follow.ApplyTheme(_theme);
        ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        if (!_following || _rows.Items.Count == 0) return;
        var height = _rows.ClientSize.Height;
        var first = _channel == LogChannel.Summary
            ? FirstVisibleSummaryRow(height)
            : Math.Max(0, _rows.Items.Count - Math.Max(1, height / _rows.ItemHeight));
        if (_rows.TopIndex != first) _rows.TopIndex = first;
    }

    private int FirstVisibleSummaryRow(int height)
    {
        var first = _rows.Items.Count - 1;
        height -= _rows.GetItemHeight(first);
        while (first > 0)
        {
            height -= _rows.GetItemHeight(first - 1);
            if (height < 0) break;
            first--;
        }
        return first;
    }

    public override void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        ClearLogIcons();
        base.ApplyTheme(theme);
        _heading.ForeColor = theme.Text;
        _heading.Image?.Dispose();
        _heading.Image = ConsoleIcons.Create("Terminal", theme.Accent, Px(19));
        _rows.BackColor = theme.Layer;
        _rows.ForeColor = theme.Text;
        _rows.ItemHeight = Px(RowHeight);
        _rows.Invalidate();
        foreach (var button in Controls.OfType<ConsoleButton>()) button.ApplyTheme(theme);
        _search.ApplyTheme(theme);
        SetFollowing(_following);
    }

    private int Px(int value) => LogicalToDeviceUnits(value);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_rows == null) return;
        var width = Width * 96 / DeviceDpi;
        Divider = Px(45);
        void Place(Control control, int x, int w, int height = 32) =>
            control.SetBounds(Px(x), (Divider - Px(height)) / 2, Px(w), Px(height));
        Place(_heading, 18, 90);
        Place(_tabs[0], 130, 60, 44);
        Place(_tabs[1], 193, 84, 44);
        Place(_tabs[2], 280, 84, 44);
        Place(_clear, width - 77, 70);
        Place(_copy, width - 148, 70);
        Place(_follow, width - 254, 98);
        var searchWidth = Math.Min(310, width / 6);
        Place(_search, width - 267 - searchWidth, searchWidth, 30);
        _rows.SetBounds(Px(5), Divider + Px(5), Width - Px(10), Height - Divider - Px(11));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearLogIcons();
            _heading.Image?.Dispose();
        }
        base.Dispose(disposing);
    }

    // 保留原生列表的选择、键盘和滚动条，在同一张缓冲画布上绘制可见行。
    private sealed class LogListBox : ListBox
    {
        public LogListBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            for (var index = TopIndex; index >= 0 && index < Items.Count; index++)
            {
                var bounds = GetItemRectangle(index);
                if (bounds.Top >= e.ClipRectangle.Bottom) break;
                if (bounds.Bottom <= e.ClipRectangle.Top) continue;
                var state = GetSelected(index) ? DrawItemState.Selected : DrawItemState.None;
                OnDrawItem(new DrawItemEventArgs(e.Graphics, Font, bounds, index, state));
            }
        }
    }
}
