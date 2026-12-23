using System.Diagnostics;
using System.Text.Json;

namespace PlantUMESReleaseConsole;

partial class MainForm
{
    internal async Task ActivateAsync(ReleaseWorkspace? selected = null)
    {
        if (_operationGate.IsBusy) return;
        try
        {
            var workspace = selected ?? _profiles.ReadActive();
            if (workspace.IsDefault && !File.Exists(_profiles.ProfilesPath)) InitializeLegacyFiles(workspace);
            var config = workspace.LoadConfig();
            if (!workspace.IsDefault && ProfileStatus.Check(config) is string problem)
                throw new InvalidDataException(problem);
            var switching = _workspace?.ProfileId != workspace.ProfileId;
            var hasChanges = !_published && (_prepared != null || _builtVersion.Length > 0 ||
                _targetVersion.Input.TextLength > 0 || _frontend.Files.Count > 0 || _backend.Files.Count > 0);
            if ((_workspace != null || selected != null) && (hasChanges || switching && workspace.IsProduction))
            {
                using var dialog = new ProfileSwitchForm(_theme, _workspace, workspace, config);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            workspace.EnsureWorkFolders();
            if (selected != null) _profiles.SaveActive(workspace.ProfileId);
            BindWorkspace(workspace, config);
        }
        catch (Exception ex)
        {
            // 重载失败时禁用发版，不能继续使用上次配置或自动切回其他环境。
            if (selected == null || _workspace?.ProfileId == selected?.ProfileId)
            {
                ResetSession();
                _workspace = null;
                _config = new ReleaseConfig();
                _sheet.Clear();
                _health.Clear();
                _environment.Text = "选择环境";
                _environment.Detail = string.Empty;
                _tips.SetToolTip(_environment, "选择已配置的环境");
                _log = new ReleaseLog(null);
            }
            var reason = ex is JsonException json ? $"JSON 格式有误，请检查第 {json.LineNumber + 1} 行。" : ex.Message;
            var message = $"配置加载失败，{reason}";
            if (_workspace != null) message += $" 当前仍为{_workspace.DisplayName}。";
            SetStatus(message, failed: true);
            _log.Error(message);
            SelectPage(Page.Release);
            return;
        }
        await RefreshVersionsAsync(initial: true);
    }

    private void InitializeLegacyFiles(ReleaseWorkspace workspace)
    {
        // 仅为从未配置过环境的单目录安装保留首次启动行为。
        if (_profiles.Discover().Any(profile => !profile.IsDefault)) return;
        Directory.CreateDirectory(workspace.ConfigDirectory);
        if (!File.Exists(workspace.ConfigPath))
        {
            var sample = Path.Combine(workspace.ConfigDirectory, "Config.sample");
            if (File.Exists(sample)) File.Copy(sample, workspace.ConfigPath);
            else ReleaseConfig.Save(workspace.ConfigPath, new ReleaseConfig());
        }
        if (!File.Exists(workspace.DatabaseConfigPath))
            DatabaseConfig.Save(workspace.DatabaseConfigPath, new DatabaseConfig());
    }

    private void ResetSession()
    {
        _prepared = null;
        _builtVersion = string.Empty;
        _published = false;
        _elapsedTime.Reset();
        _logs.Reset();
        _frontend.Clear();
        _backend.Clear();
        _targetVersion.Input.Clear();
        _localVersion.Text = _serverVersion.Text = "—";
    }

    private void BindWorkspace(ReleaseWorkspace workspace, ReleaseConfig config)
    {
        ResetSession();
        _workspace = workspace;
        _config = config;
        _sheet.Bind(config, workspace);
        _health.Bind(workspace, config);
        _log = new ReleaseLog(workspace.LogDirectory, config);
        UpdateEnvironmentCaption(workspace);
        _log.Preparation(workspace.DisplayName);
        _log.Detail($"已加载 {Path.GetRelativePath(_profiles.ConfigDirectory, workspace.ConfigPath)}");
        SetStatus("配置已加载");
    }

    private void UpdateEnvironmentCaption(ReleaseWorkspace workspace)
    {
        _environment.Text = workspace.DisplayName;
        _environment.Detail = workspace.Type.ToString();
        _tips.SetToolTip(_environment, $"{workspace.Caption} · {workspace.Type}\n{ConfigurationDisplay.FilePath(workspace.ConfigDirectory)}");
    }

    private void ShowEnvironments()
    {
        if (_operationGate.IsBusy) return;
        var menu = CreateEnvironmentMenu();
        menu.Show(_environment, 0, _environment.Height);
    }

    internal ContextMenuStrip CreateEnvironmentMenu()
    {
        var menu = NewMenu();
        try
        {
            foreach (var profile in _profiles.Discover().OrderByDescending(p => p.ProfileId == _workspace?.ProfileId))
            {
                var status = ProfileStatus.Read(profile);
                if (status.Problem != null) continue;
                var current = profile.ProfileId == _workspace?.ProfileId;
                var caption = profile.ProfileId.Equals(profile.Type.ToString(), StringComparison.OrdinalIgnoreCase) ||
                    profile.ProfileId == "prd" && profile.IsProduction ? profile.DisplayName : profile.Caption;
                var item = AddItem(menu, $"{caption}    {profile.Type}     {status.Count} 台", current ? "Check" : "Server", async () =>
                {
                    if (!current) await ActivateAsync(profile);
                });
                item.Tag = new EnvironmentLabel(caption, profile.Type.ToString(), $"{status.Count} 台");
                item.ForeColor = _theme.ProfileColor(profile.Type);
                item.ToolTipText = profile.ConfigDirectory;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            _log.Error("读取环境清单失败，请检查 Config/profiles.json。");
        }
        if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "管理环境…", "Settings2", ManageProfilesAsync);
        AddItem(menu, "环境配置目录", "FolderCog", () => OpenPath(_profiles.ConfigDirectory));
        return menu;
    }

    private async void ManageProfilesAsync()
    {
        if (_operationGate.IsBusy) return;
        using var dialog = new ProfileManagerForm(_theme, _profiles, _workspace?.ProfileId, OpenPath);
        dialog.ProfileSaved += profile =>
        {
            if (profile.ProfileId != _workspace?.ProfileId) return;
            _workspace = profile;
            UpdateEnvironmentCaption(profile);
            UpdateActions();
        };
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Selection != null)
            await ActivateAsync(dialog.Selection);
    }

    private void ShowTools()
    {
        var menu = CreateToolsMenu();
        menu.Show(_more, new Point(_more.Width, _more.Height), ToolStripDropDownDirection.BelowLeft);
    }

    internal ContextMenuStrip CreateToolsMenu()
    {
        var menu = NewMenu();
        var workspace = _workspace;
        AddItem(menu, "打开配置", "FileCog", () => OpenPath(workspace!.ConfigPath)).Enabled = workspace != null;
        AddItem(menu, "配置目录", "FolderCog", () => OpenPath(workspace?.ConfigDirectory ?? _profiles.ConfigDirectory));
        AddItem(menu, "重新加载配置", "RotateCw", async () => await ActivateAsync()).Enabled = !_operationGate.IsBusy;
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "打开产物", "FolderOpen", OpenArtifacts).Enabled = workspace != null;
        AddItem(menu, "打开日志目录", "FileText", () => OpenPath(workspace!.LogDirectory)).Enabled = workspace != null;
        return menu;
    }

    private ContextMenuStrip NewMenu()
    {
        var menu = new ContextMenuStrip
        {
            Font = Font,
            BackColor = _theme.Surface,
            ForeColor = _theme.Text,
            ShowImageMargin = true,
            Renderer = new MenuRenderer(_theme) { RoundedEdges = false },
            ImageScalingSize = new Size(Px(16), Px(16)),
            Padding = new Padding(Px(3))
        };
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        return menu;
    }

    private ToolStripMenuItem AddItem(ContextMenuStrip menu, string label, string icon, Action handler)
    {
        var image = ConsoleIcons.Create(icon, _theme.Text, Px(16));
        var item = new ToolStripMenuItem(label, image, (_, _) => handler())
        {
            ImageScaling = ToolStripItemImageScaling.None,
            Padding = new Padding(Px(3), Px(7), Px(12), Px(7))
        };
        item.Disposed += (_, _) => image.Dispose();
        menu.Items.Add(item);
        return item;
    }

    private sealed record EnvironmentLabel(string Caption, string Type, string Count);

    // WinForms 默认图标与文字使用不同的内边距，两个菜单统一按整行的中线绘制。
    private sealed class MenuRenderer(ConsoleTheme theme) : ToolStripProfessionalRenderer(new MenuColors(theme))
    {
        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            if (e.Image == null) return;
            var left = e.ToolStrip!.LogicalToDeviceUnits(9);
            var top = (e.Item.Height - e.Image.Height) / 2;
            if (e.Item.Enabled) e.Graphics.DrawImageUnscaled(e.Image, left, top);
            else ControlPaint.DrawImageDisabled(e.Graphics, e.Image, left, top, theme.Surface);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var left = e.ToolStrip!.LogicalToDeviceUnits(34);
            e.TextRectangle = new Rectangle(left, 0, e.Item.Width - left, e.Item.Height);
            e.TextFormat = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            e.TextColor = e.Item.Enabled ? e.Item.ForeColor : theme.Muted;
            if (e.Item.Tag is not EnvironmentLabel profile)
            {
                base.OnRenderItemText(e);
                return;
            }

            var padding = e.ToolStrip.LogicalToDeviceUnits(12);
            var typeWidth = e.ToolStrip.LogicalToDeviceUnits(54);
            var countWidth = e.ToolStrip.LogicalToDeviceUnits(43);
            var countLeft = e.ToolStrip.Width - e.Item.Bounds.Left - padding - countWidth;
            var typeLeft = countLeft - typeWidth;
            void DrawColumn(string value, int x, int width, TextFormatFlags align = TextFormatFlags.Left)
            {
                TextRenderer.DrawText(e.Graphics, value, e.TextFont, new Rectangle(x, 0, width, e.Item.Height),
                    e.TextColor, e.TextFormat | align | TextFormatFlags.EndEllipsis);
            }
            DrawColumn(profile.Caption, left, typeLeft - left - padding);
            DrawColumn(profile.Type, typeLeft, typeWidth);
            DrawColumn(profile.Count, countLeft, countWidth, TextFormatFlags.Right);
        }
    }

    private sealed class MenuColors(ConsoleTheme theme) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => theme.Surface;
        public override Color MenuBorder => theme.StrongStroke;
        public override Color MenuItemSelected => theme.Hover;
        public override Color MenuItemBorder => theme.Hover;
        public override Color ImageMarginGradientBegin => theme.Surface;
        public override Color ImageMarginGradientMiddle => theme.Surface;
        public override Color ImageMarginGradientEnd => theme.Surface;
        public override Color SeparatorDark => theme.StrongStroke;
        public override Color SeparatorLight => theme.Surface;
    }

    private void OpenArtifacts()
    {
        if (_workspace == null) return;
        var zip = _prepared?.PreparedFrontendZip;
        var batch = zip == null ? null : Directory.GetParent(zip)?.Parent?.FullName;
        OpenPath(Directory.Exists(batch) ? batch : _workspace.OutputDirectory);
    }

    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
