namespace PlantUMESReleaseConsole;

internal sealed class DeployConfirmationForm : Form
{
    private const int VisibleServerRows = 7;
    private readonly ConsoleTheme _theme;

    public DeployConfirmationForm(ConsoleTheme theme, ReleaseWorkspace workspace, ReleaseConfig config,
        ReleasePipeline pipeline, string remoteVersion, int completedServers = 0)
    {
        _theme = theme;
        var servers = config.Remote.EffectiveServers();
        var remaining = servers.Skip(completedServers).ToList();
        var resume = completedServers > 0;

        SuspendLayout();
        var rows = Math.Min(remaining.Count, VisibleServerRows);
        ReleaseDialogUi.Configure(this, theme, resume ? "继续发版" : "确认发版",
            new Size(640, 228 + 28 * rows), new Size(520, 250));

        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = theme.Layer, TabIndex = 1 };
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(20, 10, 20, 14)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.Controls.Add(table);

        var environment = workspace.DisplayName;
        if (!environment.Equals(workspace.ProfileId, StringComparison.OrdinalIgnoreCase))
            environment += "  ·  " + workspace.ProfileId.ToUpperInvariant();
        var scope = resume ? $"已完成 {completedServers} 台，剩余 {remaining.Count} 台" : $"共 {servers.Count} 台服务器";
        AddSection(table, ReleaseDialogUi.Heading($"{environment}　{scope}", "Rocket", theme, theme.Warning));
        var previous = string.IsNullOrWhiteSpace(remoteVersion) ? "未读取" : ConfigurationDisplay.Identifier(remoteVersion);
        AddVersion(table, $"{previous}   →   {pipeline.TargetVersion}");

        AddSection(table, ReleaseDialogUi.Heading(resume ? "待发布的服务器" : "发布服务器", "Server", theme));
        AddSection(table, ServerTable(remaining));

        var confirm = ReleaseDialogUi.Button(resume ? "继续发版" : "确认发版", theme, primary: true);
        confirm.DialogResult = DialogResult.OK;
        Controls.Add(body);
        Controls.Add(ReleaseDialogUi.Actions(this, theme, confirm));
        AcceptButton = CancelButton;
        Load += (_, _) => ActiveControl = (Control?)CancelButton;
        ResumeLayout();
    }

    private static void AddSection(TableLayoutPanel table, Control section)
    {
        table.Controls.Add(section, 0, table.RowCount++);
        table.SetColumnSpan(section, 2);
    }

    private void AddVersion(TableLayoutPanel table, string value)
    {
        var row = table.RowCount++;
        table.Controls.Add(new Label
        {
            Text = "MES 版本",
            AutoSize = true,
            ForeColor = _theme.Secondary,
            Margin = new Padding(0, 4, 0, 4)
        }, 0, row);
        table.Controls.Add(new Label
        {
            Text = value,
            UseMnemonic = false,
            AutoSize = true,
            ForeColor = _theme.Accent,
            Font = ConsoleFonts.Ui(14, bold: true),
            Margin = new Padding(0, 4, 0, 4)
        }, 1, row);
    }

    private DataGridView ServerTable(IReadOnlyList<RemoteServerConfig> servers)
    {
        var grid = new DataGridView
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 0, 0, 6),
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            BackgroundColor = _theme.Layer,
            GridColor = _theme.Stroke,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AccessibleName = "按发布顺序排列的服务器"
        };
        grid.ColumnHeadersDefaultCellStyle = RowStyle(_theme.Control, _theme.Secondary);
        grid.DefaultCellStyle = RowStyle(_theme.Layer, _theme.Text);
        grid.DefaultCellStyle.SelectionBackColor = _theme.Selected;
        foreach (var (title, weight) in new[] { ("服务器", 42), ("主机地址与端口", 58) })
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                FillWeight = weight,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
        }
        foreach (var server in servers)
        {
            grid.Rows.Add(ConfigurationDisplay.Identifier(server.DisplayName),
                $"{ConfigurationDisplay.Host(server.Ssh.Host)}:{server.Ssh.Port}");
        }
        grid.CurrentCell = null;
        void ResizeRows(object? sender, EventArgs e)
        {
            grid.ColumnHeadersHeight = grid.Font.Height + grid.LogicalToDeviceUnits(10);
            var height = grid.Font.Height + grid.LogicalToDeviceUnits(9);
            foreach (DataGridViewRow row in grid.Rows) row.Height = height;
            grid.Height = grid.ColumnHeadersHeight + height * Math.Min(servers.Count, VisibleServerRows);
        }
        grid.HandleCreated += ResizeRows;
        grid.DpiChangedAfterParent += ResizeRows;
        return grid;
    }

    private static DataGridViewCellStyle RowStyle(Color background, Color text)
    {
        return new DataGridViewCellStyle
        {
            BackColor = background,
            ForeColor = text,
            SelectionBackColor = background,
            SelectionForeColor = text,
            Padding = new Padding(6, 0, 0, 0)
        };
    }
}
