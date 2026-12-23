namespace PlantUMESReleaseConsole;

internal sealed class ExtraFilePicker : UserControl
{
    private readonly List<string> _files = new();
    private readonly ConsoleButton _pick;
    private readonly ConsoleButton _manage = new("管理", "", ButtonStyle.Plain);
    private readonly bool _backend;
    private ConsoleTheme _theme = ConsoleTheme.Dark;

    public ExtraFilePicker(bool backend)
    {
        _backend = backend;
        _pick = new ConsoleButton(backend ? "后端 JAR" : "前端文件", "FileUp", ButtonStyle.Drop);
        _pick.Click += (_, _) => Browse(this);
        _manage.Click += (_, _) => Manage();
        Controls.AddRange(new Control[] { _pick, _manage });
        EnableDrop(_pick);
        RefreshCaption();
    }

    public event EventHandler? FilesChanged;
    public IReadOnlyList<string> Files => _files;

    public void SetTextSizes(float labelSize, float hintSize)
    {
        _pick.SetTextSize(labelSize, hintSize);
        _manage.SetTextSize(12.5f);
    }

    public void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        BackColor = theme.Layer;
        _pick.Tint = _backend ? theme.Warning : theme.Frontend;
        _pick.ApplyTheme(theme);
        _manage.ApplyTheme(theme);
        _manage.ForeColor = theme.Accent;
    }

    public void Clear()
    {
        _files.Clear();
        RefreshCaption();
    }

    private void RefreshCaption()
    {
        _manage.Visible = _files.Count > 0;
        _pick.HasFiles = _files.Count > 0;
        _pick.Detail = _files.Count switch
        {
            0 => "拖入或点击上传",
            1 => Path.GetFileName(_files[0]),
            _ => $"{_files.Count} 个文件"
        };
        _pick.Invalidate();
        PerformLayout();
        FilesChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_pick == null) return;
        var width = _files.Count > 0 ? LogicalToDeviceUnits(42) : 0;
        _pick.SetBounds(0, 0, Width - width, Height);
        _manage.SetBounds(Width - width, 0, width, Height);
    }

    private void EnableDrop(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += (_, e) => e.Effect = Enabled && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy : DragDropEffects.None;
        control.DragDrop += (_, e) =>
        {
            if (Enabled && e.Data?.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
        };
    }

    private void Browse(IWin32Window owner)
    {
        using var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "添加" + _pick.Text,
            Filter = _backend ? "后端 JAR|*.jar" : "前端文件（不支持 EXE）|*.*"
        };
        if (dialog.ShowDialog(owner) == DialogResult.OK) AddFiles(dialog.FileNames);
    }

    internal void AddFiles(IEnumerable<string> paths)
    {
        var rejected = new List<string>();
        var added = false;
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            var allowed = _backend ? name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                : !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            if (!allowed || !File.Exists(path))
            {
                rejected.Add(name);
                continue;
            }
            _files.RemoveAll(file => string.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase));
            _files.Add(path);
            added = true;
        }
        if (added) RefreshCaption();
        if (rejected.Count == 0) return;
        var rule = _backend ? "后端只接受 JAR 文件" : "前端不接受 EXE 文件";
        MessageBox.Show($"{rule}，已跳过无效文件：\n{string.Join("\n", rejected)}", "文件已拒绝",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void Manage()
    {
        using var dialog = new Form();
        ReleaseDialogUi.Configure(dialog, _theme, "管理" + _pick.Text, new Size(640, 380));
        dialog.Padding = new Padding(16);
        var list = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = _theme.Layer,
            ForeColor = _theme.Text,
            BorderStyle = BorderStyle.None,
            IntegralHeight = false,
            HorizontalScrollbar = true,
            SelectionMode = SelectionMode.MultiExtended
        };
        EnableDrop(list);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(0, 12, 0, 0) };
        var add = ReleaseDialogUi.Button("继续添加", _theme);
        var remove = ReleaseDialogUi.Button("移除所选", _theme);
        var clear = ReleaseDialogUi.Button("清空", _theme);
        var done = ReleaseDialogUi.Button("完成", _theme, true);
        actions.Controls.AddRange(new Control[] { add, remove, clear, done });
        dialog.Controls.Add(list);
        dialog.Controls.Add(actions);
        done.DialogResult = DialogResult.OK;
        dialog.AcceptButton = done;
        add.Click += (_, _) => Browse(dialog);
        clear.Click += (_, _) => Clear();
        remove.Click += (_, _) =>
        {
            foreach (var i in list.SelectedIndices.Cast<int>().OrderDescending()) _files.RemoveAt(i);
            RefreshCaption();
        };
        list.SelectedIndexChanged += (_, _) => remove.Enabled = list.SelectedIndices.Count > 0;
        void RefreshList(object? sender, EventArgs args)
        {
            list.Items.Clear();
            list.Items.AddRange(_files.ToArray());
            clear.Enabled = _files.Count > 0;
            remove.Enabled = false;
        }
        FilesChanged += RefreshList;
        RefreshList(this, EventArgs.Empty);
        try { dialog.ShowDialog(this); }
        finally { FilesChanged -= RefreshList; }
    }
}
