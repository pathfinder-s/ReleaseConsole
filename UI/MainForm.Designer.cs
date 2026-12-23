#nullable enable

namespace PlantUMESReleaseConsole;

partial class MainForm
{
    private readonly Panel _header = new();
    private readonly PictureBox _logo = new() { SizeMode = PictureBoxSizeMode.CenterImage };
    private readonly Panel _releasePage = new();
    private readonly ConfigurationSheet _sheet = new() { Visible = false };
    private readonly HealthSheet _health = new() { Visible = false };
    private readonly Label _brand = Caption("PlantUMES");
    private readonly Label _subtitle = Caption("发版控制台");
    private readonly Panel _brandDivider = new();
    private readonly Panel _tabDivider = new();
    private readonly ConsoleButton _environment = new("选择环境", "ChevronDown", ButtonStyle.Environment);
    private readonly ConsoleButton _releaseTab = new("发版", "Rocket", ButtonStyle.Tab) { Selected = true };
    private readonly ConsoleButton _healthTab = new("健康检查", "Activity", ButtonStyle.Tab);
    private readonly ConsoleButton _configTab = new("配置", "Settings2", ButtonStyle.Tab);
    private readonly ConsoleButton _toggleTheme = new("浅色模式", "SunMedium", ButtonStyle.Plain);
    private readonly ConsoleButton _fullScreen = new("全屏", "Maximize", ButtonStyle.Plain);
    private readonly ConsoleButton _more = new("", "Ellipsis", ButtonStyle.Plain) { AccessibleName = "更多操作" };
    private readonly ConsoleButton _check = new("环境检查", "ClipboardCheck");
    private readonly ConsoleButton _connect = new("测试连接", "Cable");
    private readonly ConsoleButton _services = new("服务状态", "Activity");
    private readonly ConsoleButton _refresh = new("刷新版本", "RefreshCw");
    private readonly ConsolePanel _work = new();
    private readonly Label _localLabel = Caption("本地客户端");
    private readonly Label _remoteLabel = Caption("服务器 MES");
    private readonly Label _targetLabel = Caption("目标版本");
    private readonly Label _localVersion = VersionLabel();
    private readonly Label _serverVersion = VersionLabel();
    private readonly ConsoleButton _copyServerVersion = new("", "Copy", ButtonStyle.Plain)
    {
        AccessibleName = "使用 MES 服务器版本作为目标版本"
    };
    private readonly ConsoleTextField _targetVersion = new("输入版本号");
    private readonly ExtraFilePicker _frontend = new(backend: false);
    private readonly ExtraFilePicker _backend = new(backend: true);
    private readonly ConsoleButton _build = new("编译打包", "Hammer", ButtonStyle.Step);
    private readonly ConsoleButton _generate = new("替换生成", "Package", ButtonStyle.Step);
    private readonly ConsoleButton _deploy = new("执行发版", "Rocket", ButtonStyle.Step);
    private readonly Label _firstArrow = new();
    private readonly Label _secondArrow = new();
    private readonly Panel _stepDivider = new();
    private readonly ServerProgress _progress = new() { Visible = false };
    private readonly Label _status = new()
    {
        TextAlign = ContentAlignment.MiddleLeft, ImageAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true, UseMnemonic = false
    };
    private readonly ConsoleButton _stop = new("停止任务", "Square");
    private readonly ExecutionLogView _logs = new();
    private readonly Label _stage = Caption("");
    private readonly Label _elapsed = Caption("");
    private readonly Label _signature = new()
    {
        Text = $"Version {typeof(MainForm).Assembly.GetName().Version!.ToString(3)} Designed By yangjun1",
        TextAlign = ContentAlignment.MiddleRight,
        Font = ConsoleFonts.Latin(12.5f),
        UseMnemonic = false
    };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly ToolTip _tips = new();

    private static Label Caption(string text) => new()
    {
        Text = text, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false
    };

    private static Label VersionLabel() => new()
    {
        Text = "—", AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft
    };

    private void InitializeComponent()
    {
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        BackColor = _theme.Window;
        ForeColor = _theme.Text;
        Font = ConsoleFonts.Ui(13.5f);
        _brand.Font = ConsoleFonts.Latin(17, semibold: true);
        _subtitle.Font = ConsoleFonts.Ui(15);
        _releaseTab.SetTextSize(14);
        _healthTab.SetTextSize(14);
        _configTab.SetTextSize(14);
        _stop.SetTextSize(13);
        _stage.Font = _elapsed.Font = ConsoleFonts.Ui(12.5f);
        StartPosition = FormStartPosition.CenterScreen;
        Name = "MainForm";
        Text = "PlantUMES 发版控制台";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(Px(1320), Px(810));
        DoubleBuffered = true;
        _header.Controls.AddRange([_logo, _brand, _subtitle, _brandDivider, _environment, _tabDivider, _releaseTab,
            _healthTab, _configTab, _toggleTheme, _fullScreen, _more]);
        _work.Controls.AddRange([_localLabel, _localVersion, _remoteLabel, _serverVersion, _copyServerVersion, _targetLabel,
            _targetVersion, _frontend, _backend, _build, _firstArrow, _generate, _secondArrow, _deploy,
            _stepDivider, _status, _progress, _stop]);
        _releasePage.Controls.AddRange([_check, _connect, _services, _refresh, _work, _logs]);
        Controls.AddRange([_header, _releasePage, _sheet, _health, _stage, _elapsed, _signature]);

        _tips.SetToolTip(_more, "配置和目录");
        _tips.SetToolTip(_releaseTab, ReleaseWorkflowHint());
        _tips.SetToolTip(_generate, "使用编译输出替换文件并生成发布包");
        _tips.SetToolTip(_fullScreen, "切换全屏 (F11)");
        _tips.SetToolTip(_copyServerVersion, "使用 MES 服务器版本作为目标版本");
        _targetVersion.Input.AccessibleName = "目标版本";
        _environment.Click += (_, _) => ShowEnvironments();
        _releaseTab.Click += (_, _) => SelectPage(Page.Release);
        _healthTab.Click += (_, _) => SelectPage(Page.Health);
        _configTab.Click += (_, _) => SelectPage(Page.Config);
        _health.CheckRequested += async targets => await RunHealthChecksAsync(targets);
        _toggleTheme.Click += (_, _) => ApplyTheme(_theme.IsDark ? ConsoleTheme.Light : ConsoleTheme.Dark);
        _fullScreen.Click += (_, _) => ToggleFullScreen();
        _more.Click += (_, _) => ShowTools();
        _check.Click += async (_, _) => await CheckEnvironmentAsync();
        _connect.Click += async (_, _) => await TestConnectionsAsync();
        _services.Click += async (_, _) => await CheckServiceStatusAsync();
        _refresh.Click += async (_, _) => await RefreshVersionsAsync();
        _copyServerVersion.Click += (_, _) => CopyServerVersionToTarget();
        _targetVersion.Input.TextChanged += (_, _) => OnTargetChanged();
        _frontend.FilesChanged += (_, _) => OnExtraFilesChanged();
        _backend.FilesChanged += (_, _) => OnExtraFilesChanged();
        _build.Click += async (_, _) => await BuildAsync();
        _generate.Click += async (_, _) => await GenerateAsync();
        _deploy.Click += async (_, _) => await DeployAsync();
        _stop.Click += (_, _) => StopCurrent();
        _timer.Tick += (_, _) => RefreshLogAndTime();
        Resize += (_, _) => ArrangeWindow();
        DpiChanged += (_, _) => BeginInvoke(() => ApplyTheme(_theme));
        ResumeLayout(false);
    }

    private int Px(int logical) => LogicalToDeviceUnits(logical);

    private void Place(Control control, int x, int y, int width, int height)
    {
        control.SetBounds(Px(x), Px(y), Px(width), Px(height));
    }

    private int PlaceCaption(Label label, int x, int y, int height)
    {
        var pixels = TextRenderer.MeasureText(label.Text, label.Font).Width;
        var width = (int)Math.Ceiling(pixels * 96d / DeviceDpi) + 2;
        Place(label, x, y, width, height);
        return x + width;
    }

    private void ArrangeWindow()
    {
        if (WindowState == FormWindowState.Minimized || ClientSize.Width <= 0) return;
        var logicalWidth = ClientSize.Width * 96 / DeviceDpi;
        var logicalHeight = ClientSize.Height * 96 / DeviceDpi;
        ApplyTypography(logicalWidth);
        var margin = Math.Clamp(logicalWidth / 70, 12, 28);
        var width = Math.Max(772, logicalWidth - 2 * margin);
        var compact = logicalHeight < 790;
        var top = compact ? 46 : 54;
        var gap = compact ? 10 : 14;
        var footer = compact ? 31 : 36;
        var height = Math.Max(385, logicalHeight - top) - footer;
        Place(_header, margin, 0, width, top);
        Place(_releasePage, margin, top, width, height);
        Place(_sheet, margin, top, width, height);
        Place(_health, margin, top, width, height);
        ArrangeHeader(width, top);
        var commandWidth = width < 1150 ? 104 : 111;
        var x = 0;
        foreach (var command in new[] { _check, _connect, _services, _refresh })
        {
            Place(command, x, 0, commandWidth, 34);
            x += commandWidth + 7;
        }
        var firstRow = width < 940 ? 106 : compact ? 62 : 72;
        var secondRow = compact ? 60 : 70;
        var workY = 34 + gap;
        Place(_work, 0, workY, width, firstRow + secondRow);
        _work.Divider = Px(firstRow);
        ArrangeVersions(width, firstRow);
        ArrangeSteps(width, firstRow, secondRow);
        var logsY = workY + firstRow + secondRow + gap;
        Place(_logs, 0, logsY, width, height - logsY);
        var footerY = top + height;
        Place(_stage, margin + 2, footerY, 100, footer);
        Place(_elapsed, margin + 110, footerY, 195, footer);
        Place(_signature, margin + 310, footerY, width - 310, footer);
    }

    private void ApplyTypography(int width)
    {
        var wide = width >= 1650;
        var compact = width <= 1340;
        var narrow = width <= 1190;
        var toolSize = wide ? 14 : 13;
        _environment.SetTextSize(toolSize);
        _toggleTheme.SetTextSize(toolSize);
        _fullScreen.SetTextSize(toolSize);
        _logs.SetTextSizes(wide ? 14.5f : width <= 1030 ? 13 : 13.5f, toolSize);

        var commandSize = wide ? 14.5f : compact ? 13 : 13.5f;
        foreach (var command in new[] { _check, _connect, _services, _refresh })
            command.SetTextSize(commandSize);

        var versionSize = wide ? 17 : narrow ? 14 : compact ? 15 : 16;
        _localVersion.Font = _serverVersion.Font = ConsoleFonts.Version(versionSize);
        _localLabel.Font = _remoteLabel.Font = _targetLabel.Font = ConsoleFonts.Ui(wide ? 14 : narrow ? 12.5f : 13.5f);
        _targetVersion.Input.Font = ConsoleFonts.Version(narrow ? 14 : 15.5f);
        foreach (var picker in new[] { _frontend, _backend })
            picker.SetTextSizes(wide ? 14 : commandSize, wide ? 13 : compact ? 12 : 12.5f);

        foreach (var step in new[] { _build, _generate, _deploy })
            step.SetTextSize(wide ? 15.5f : narrow ? 13.5f : 14.5f);
        _status.Font = ConsoleFonts.Ui(wide ? 14.5f : narrow ? 13 : 13.5f);
    }

    private void ArrangeHeader(int width, int height)
    {
        var middle = height / 2;
        var compact = width < 958;
        var brandWidth = compact ? 132 : 221;
        _subtitle.Visible = !compact;
        Place(_logo, 0, 0, 25, height);
        var subtitleX = PlaceCaption(_brand, 32, 0, height);
        PlaceCaption(_subtitle, subtitleX, 0, height);
        Place(_brandDivider, brandWidth + 16, middle - 9, 1, 18);
        var environmentWidth = Math.Clamp((int)Math.Ceiling(
            TextRenderer.MeasureText(_environment.Text, _environment.Font).Width * 96d / DeviceDpi) + 99, 155, 187);
        Place(_environment, brandWidth + 26, middle - 17, environmentWidth, 34);
        var divider = brandWidth + environmentWidth + 37;
        Place(_tabDivider, divider, middle - 9, 1, 18);
        var iconsOnly = width - divider < 536;
        _toggleTheme.Text = iconsOnly ? "" : _theme.IsDark ? "浅色模式" : "深色模式";
        _fullScreen.Text = iconsOnly ? "" : _fullScreenActive ? "退出全屏" : "全屏";
        _toggleTheme.AccessibleName = _theme.IsDark ? "浅色模式" : "深色模式";
        _fullScreen.AccessibleName = _fullScreenActive ? "退出全屏" : "全屏";
        Place(_releaseTab, divider + 8, 0, 76, height - 1);
        Place(_healthTab, divider + 86, 0, 109, height - 1);
        Place(_configTab, divider + 197, 0, 76, height - 1);
        Place(_toggleTheme, width - (iconsOnly ? 111 : 241), middle - 17, iconsOnly ? 35 : 108, 34);
        Place(_fullScreen, width - (iconsOnly ? 73 : 131), middle - 17, iconsOnly ? 35 : 90, 34);
        Place(_more, width - 35, middle - 17, 35, 34);
    }

    private void ArrangeVersions(int width, int height)
    {
        var stacked = width < 940;
        var middle = stacked ? 26 : height / 2;
        var inset = width < 1150 ? 14 : 21;
        var picker = stacked ? 225 : Math.Clamp((width - 635) / 2, 148, Math.Min(280, width * 18 / 100));
        var pickerY = stacked ? 52 : middle - 22;
        var pickerX = stacked ? inset : width - inset - 2 * picker - 12;
        Place(_frontend, pickerX, pickerY, picker, 44);
        Place(_backend, pickerX + picker + 12, pickerY, picker, 44);

        var versionsEnd = stacked ? width : pickerX;
        var spacing = Math.Clamp((versionsEnd - 560) / 5, 12, 58);
        var versionWidth = Math.Clamp((versionsEnd - 2 * spacing - 412) / 2, 98, 122);
        var localX = PlaceCaption(_localLabel, inset, middle - 17, 34);
        var serverX = PlaceCaption(_remoteLabel, localX + versionWidth + spacing, middle - 17, 34);
        Place(_localVersion, localX, middle - 17, versionWidth, 34);
        var serverTextWidth = Math.Clamp((int)Math.Ceiling(
            TextRenderer.MeasureText(_serverVersion.Text, _serverVersion.Font).Width * 96d / DeviceDpi) + 2, 18, versionWidth);
        Place(_serverVersion, serverX, middle - 17, serverTextWidth, 34);
        var copyX = serverX + serverTextWidth;
        Place(_copyServerVersion, copyX, middle - 15, 28, 30);
        var targetLabelX = Math.Max(serverX + versionWidth + spacing, copyX + 28 + spacing);
        var targetInputX = PlaceCaption(_targetLabel, targetLabelX, middle - 17, 34);
        Place(_targetVersion, targetInputX, middle - 18, Math.Min(240, versionsEnd - targetInputX - 17), 36);
    }

    private void ArrangeSteps(int width, int y, int height)
    {
        var middle = y + height / 2;
        var inset = width < 1150 ? 14 : 21;
        var step = Math.Clamp(width / 10, 116, 160);
        var gap = Math.Clamp(width / 30, 25, 50);
        var end = inset + step * 3 + gap * 2;
        Place(_build, inset, middle - 19, step, 38);
        Place(_firstArrow, inset + step, middle - 14, gap, 28);
        Place(_generate, inset + step + gap, middle - 19, step, 38);
        Place(_secondArrow, inset + 2 * step + gap, middle - 14, gap, 28);
        Place(_deploy, end - step, middle - 19, step, 38);
        Place(_stepDivider, end + inset, middle - 11, 1, 22);
        var start = end + inset * 2;
        var stopWidth = _stop.Text.Length > 4 ? 135 : 109;
        var stopX = width - inset - stopWidth;
        var available = stopX - start - 8;
        var progressWidth = _deploying ? Math.Clamp(available - 315, 0, 260) : 0;
        _progress.Visible = progressWidth > 60;
        Place(_status, start, middle - 22, available - (_progress.Visible ? progressWidth : 0), 44);
        Place(_progress, stopX - progressWidth, middle - 3, Math.Max(0, progressWidth - 20), 6);
        Place(_stop, stopX, middle - 16, stopWidth, 32);
    }

    private void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        theme.ApplyTitleBar(this);
        BackColor = theme.Window;
        ForeColor = theme.Text;
        _work.ApplyTheme(theme);
        _progress.Theme = theme;
        _progress.Invalidate();
        _header.BackColor = _releasePage.BackColor = theme.Window;
        _brandDivider.BackColor = _tabDivider.BackColor = _stepDivider.BackColor = theme.StrongStroke;
        _targetVersion.ApplyTheme(theme);
        _frontend.ApplyTheme(theme);
        _backend.ApplyTheme(theme);
        _logs.ApplyTheme(theme);
        _sheet.ApplyTheme(theme);
        _health.ApplyTheme(theme);
        _localLabel.ForeColor = _remoteLabel.ForeColor = _targetLabel.ForeColor = _elapsed.ForeColor = theme.Secondary;
        _signature.ForeColor = theme.Secondary;
        _copyServerVersion.Tint = theme.Accent;
        _toggleTheme.Text = theme.IsDark ? "浅色模式" : "深色模式";
        _toggleTheme.Glyph = theme.IsDark ? "SunMedium" : "Moon";
        foreach (var button in _header.Controls.OfType<ConsoleButton>().Concat(_releasePage.Controls.OfType<ConsoleButton>()))
            button.ApplyTheme(theme);
        _logo.Image?.Dispose();
        _logo.Image = ConsoleIcons.Create("Brand", Color.White, Px(25));
        SetImage(_firstArrow, "ChevronRight", theme.Muted, 16);
        SetImage(_secondArrow, "ChevronRight", theme.Muted, 16);
        SetImage(_elapsed, "Clock3", theme.Secondary, 15);
        _elapsed.ImageAlign = ContentAlignment.MiddleLeft;
        UpdateActions();
        ArrangeWindow();
    }

    private void SetImage(Label label, string glyph, Color color, int size)
    {
        label.Image?.Dispose();
        label.Image = ConsoleIcons.Create(glyph, color, Px(size));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _tips.Dispose();
            _cts?.Dispose();
            _logo.Image?.Dispose();
            Icon?.Dispose();
            foreach (var label in new[] { _firstArrow, _secondArrow, _elapsed, _status })
                label.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
