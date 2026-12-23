namespace PlantUMESReleaseConsole;

// 表头、行高、选中样式和键盘行为在四组节点与 DB 子表之间共用。
internal sealed class HealthGrid : DataGridView
{
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    public event Action<object>? Inspect;
    public event Action<object>? Pick;

    public HealthGrid(string label)
    {
        AccessibleName = label;
        DoubleBuffered = true;
        ReadOnly = true;
        RowHeadersVisible = false;
        MultiSelect = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = AllowUserToResizeColumns = false;
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        BorderStyle = BorderStyle.None;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        EnableHeadersVisualStyles = false;
        ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable;
        StandardTab = true;
        ApplyTheme(_theme);
    }

    public void Headings(params (string Title, int Width)[] columns)
    {
        Columns.Clear();
        foreach (var (title, width) in columns)
            Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                FillWeight = width,
                MinimumWidth = LogicalToDeviceUnits(width * 9 / 10)
            });
    }

    public void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        GridColor = theme.Stroke;
        BackgroundColor = theme.Layer;
        Font = ConsoleFonts.Ui(13);
        ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = theme.Control, ForeColor = theme.Secondary, Font = ConsoleFonts.Ui(12.5f),
            SelectionBackColor = theme.Control, SelectionForeColor = theme.Secondary,
            Padding = new Padding(LogicalToDeviceUnits(4), 0, 0, 0)
        };
        DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = theme.Layer, ForeColor = theme.Text, Font = Font,
            SelectionBackColor = theme.Selected, SelectionForeColor = theme.Text,
            Padding = ColumnHeadersDefaultCellStyle.Padding
        };
        ColumnHeadersHeight = LogicalToDeviceUnits(27);
        RowTemplate.Height = LogicalToDeviceUnits(31);
    }

    public DataGridViewRow Add(object? tag, params string[] values)
    {
        var row = Rows[Rows.Add(values)];
        row.Tag = tag;
        return row;
    }

    public void Tint(DataGridViewCell cell, HealthLevel level)
    {
        cell.Style.SelectionForeColor = cell.Style.ForeColor = level switch
        {
            HealthLevel.Error => _theme.Danger,
            HealthLevel.Warning => _theme.Warning,
            HealthLevel.Normal => _theme.Success,
            _ => _theme.Secondary
        };
    }

    public void SetMeter(DataGridViewCell cell, decimal percent, bool warning)
    {
        cell.Tag = Math.Clamp(percent / 100m, 0m, 1m);
        cell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        cell.Style.Padding = new Padding(0, 0, LogicalToDeviceUnits(7), 0);
        if (warning) Tint(cell, HealthLevel.Warning);
    }

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        base.OnCellPainting(e);
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || Rows[e.RowIndex].Cells[e.ColumnIndex].Tag is not decimal ratio)
            return;
        var width = e.CellBounds.Width - LogicalToDeviceUnits(68);
        if (width < LogicalToDeviceUnits(22) || e.Graphics == null) return;
        e.Paint(e.ClipBounds, DataGridViewPaintParts.All);
        var height = LogicalToDeviceUnits(4);
        var bar = new Rectangle(e.CellBounds.Left + LogicalToDeviceUnits(5),
            e.CellBounds.Top + (e.CellBounds.Height - height) / 2, width, height);
        using var track = new SolidBrush(_theme.StrongStroke);
        using var fill = new SolidBrush(e.CellStyle?.ForeColor == _theme.Warning ? _theme.Warning : _theme.Accent);
        e.Graphics.FillRectangle(track, bar);
        bar.Width = (int)Math.Round(width * ratio);
        e.Graphics.FillRectangle(fill, bar);
        e.Handled = true;
    }

    protected override void OnCellClick(DataGridViewCellEventArgs e)
    {
        base.OnCellClick(e);
        if (e.RowIndex >= 0 && Rows[e.RowIndex].Tag is { } item) Pick?.Invoke(item);
    }

    protected override void OnCellDoubleClick(DataGridViewCellEventArgs e)
    {
        base.OnCellDoubleClick(e);
        if (e.RowIndex >= 0 && Rows[e.RowIndex].Tag is { } item) Inspect?.Invoke(item);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Enter && CurrentRow?.Tag is { } item)
        {
            Inspect?.Invoke(item);
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageDown or Keys.PageUp &&
            CurrentRow?.Tag is { } item) Pick?.Invoke(item);
    }
}
