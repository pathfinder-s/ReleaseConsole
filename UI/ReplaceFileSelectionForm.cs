namespace PlantUMESReleaseConsole;

public sealed class ReplaceFileSelectionForm : Form
{
    private readonly CheckedListBox _clientList = new();
    private readonly CheckedListBox _serverList = new();
    private readonly IReadOnlyList<FrontendReplaceCandidate> _clientCandidates;
    private readonly IReadOnlyList<BackendJarCandidate> _serverCandidates;

    public ReleaseFileSelectionResult Selection => new ReleaseFileSelectionResult(
        _clientList.CheckedIndices.Cast<int>().Select(index => _clientCandidates[index].SourcePath).ToList(),
        _serverList.CheckedIndices.Cast<int>().Select(index => _serverCandidates[index].SourcePath).ToList());

    public ReplaceFileSelectionForm(IReadOnlyList<FrontendReplaceCandidate> clientCandidates,
        IReadOnlyList<BackendJarCandidate> serverCandidates)
        : this(clientCandidates, serverCandidates, ConsoleTheme.Dark)
    {
    }

    internal ReplaceFileSelectionForm(IReadOnlyList<FrontendReplaceCandidate> clientCandidates,
        IReadOnlyList<BackendJarCandidate> serverCandidates, ConsoleTheme theme)
    {
        _clientCandidates = clientCandidates;
        _serverCandidates = serverCandidates;

        SuspendLayout();
        ReleaseDialogUi.Configure(this, theme, "选择替换文件", new Size(940, 560));
        LoadCandidates();
        var columns = new TableLayoutPanel
        {
            TabIndex = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 6, 12, 0),
            ColumnCount = 2,
            RowCount = 1
        };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        columns.Controls.Add(BuildColumn(theme, "前端文件", "FileCode", _clientList, "全选 DLL", SelectAllClientDll), 0, 0);
        columns.Controls.Add(BuildColumn(theme, "后端 JAR", "Package", _serverList, "全选 JAR", SelectAllServerJars), 1, 0);
        Controls.Add(columns);

        var confirm = ReleaseDialogUi.Button("确认生成", theme, primary: true);
        confirm.Click += (_, _) => Confirm();
        Controls.Add(ReleaseDialogUi.Actions(this, theme, confirm));
        Load += (_, _) => ActiveControl = _clientList;
        ResumeLayout();
    }

    private static Control BuildColumn(ConsoleTheme theme, string title, string icon, CheckedListBox list,
        string actionName, Action selectAll)
    {
        var column = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(6, 0, 6, 0),
            ColumnCount = 2,
            RowCount = 2
        };
        column.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        column.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        column.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        column.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        string Caption(int selected) => $"{title}   {selected} / {list.Items.Count}";
        var heading = ReleaseDialogUi.Heading(Caption(list.CheckedItems.Count), icon, theme);
        list.ItemCheck += (_, e) =>
        {
            // ItemCheck 在真正写入勾选状态前触发。
            var selected = list.CheckedItems.Count;
            if (e.CurrentValue == CheckState.Checked) selected--;
            if (e.NewValue == CheckState.Checked) selected++;
            heading.Text = Caption(selected);
        };
        column.Controls.Add(heading, 0, 0);
        var select = ReleaseDialogUi.Button(actionName, theme);
        select.Anchor = AnchorStyles.Right;
        select.Click += (_, _) => selectAll();
        column.Controls.Add(select, 1, 0);

        list.AccessibleName = title;
        list.Dock = DockStyle.Fill;
        list.Margin = Padding.Empty;
        list.BorderStyle = BorderStyle.None;
        list.IntegralHeight = false;
        list.HorizontalScrollbar = true;
        list.CheckOnClick = true;
        list.BackColor = theme.Layer;
        list.ForeColor = theme.Text;
        list.Font = ConsoleFonts.Mono();
        column.Controls.Add(list, 0, 1);
        column.SetColumnSpan(list, 2);
        return column;
    }

    private void LoadCandidates()
    {
        foreach (var candidate in _clientCandidates)
        {
            _clientList.Items.Add($"{candidate.FileName,-26}  {candidate.LastWriteTime:yyyy-MM-dd HH:mm:ss}", candidate.Selected);
        }

        foreach (var candidate in _serverCandidates)
        {
            _serverList.Items.Add($"{candidate.FileName,-26}  {candidate.LastWriteTime:yyyy-MM-dd HH:mm:ss}", candidate.Selected);
        }
    }

    private void SelectAllClientDll()
    {
        for (var i = 0; i < _clientCandidates.Count; i++)
        {
            if (Path.GetExtension(_clientCandidates[i].FileName).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                _clientList.SetItemChecked(i, true);
            }
        }
    }

    private void SelectAllServerJars()
    {
        for (var i = 0; i < _serverCandidates.Count; i++)
        {
            _serverList.SetItemChecked(i, true);
        }
    }

    private void Confirm()
    {
        if (_clientList.CheckedItems.Count == 0)
        {
            MessageBox.Show(this, "请至少选择一个前端文件。", "未选择文件", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_serverList.CheckedItems.Count == 0)
        {
            MessageBox.Show(this, "请至少选择一个后端 JAR。", "未选择 JAR", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
    }
}
