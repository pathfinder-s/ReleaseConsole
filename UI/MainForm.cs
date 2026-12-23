using System.Diagnostics;

namespace PlantUMESReleaseConsole;

public sealed partial class MainForm : Form
{
    private readonly UiOperationGate _operationGate = new();
    private readonly Stopwatch _elapsedTime = new();
    private long _elapsedSeconds = -1;
    private readonly ReleaseProfileStore _profiles;
    private ReleaseWorkspace? _workspace;
    private ReleaseConfig _config = new();
    private ReleaseLog _log = new(null);
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    private ReleasePipeline? _prepared;
    private CancellationTokenSource? _cts;
    private string _builtVersion = string.Empty;
    private bool _published;
    private bool _failed;
    private bool _fullScreenActive;
    private FormWindowState _previousState;
    private Rectangle _previousBounds;

    public MainForm() : this(AppContext.BaseDirectory) { }

    internal MainForm(string baseDirectory)
    {
        _profiles = new ReleaseProfileStore(baseDirectory);
        InitializeComponent();
        WindowState = FormWindowState.Maximized;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        MinimumSize = SizeFromClientSize(new Size(Px(800), Px(435)));
        ApplyTheme(_theme);
        _timer.Start();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // 绑定环境会同步重绘按钮，先让窗口和日志列表完成首帧绘制。
        Refresh();
        await ActivateAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_operationGate.IsBusy && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            MessageBox.Show(this, "当前任务尚未结束。请先停止任务或等待执行完成。", "任务进行中");
        }
        base.OnFormClosing(e);
    }

    private enum Page { Release, Health, Config }

    private void SelectPage(Page page)
    {
        _releasePage.Visible = _stage.Visible = _elapsed.Visible = _releaseTab.Selected = page == Page.Release;
        _health.Visible = _healthTab.Selected = page == Page.Health;
        _sheet.Visible = _configTab.Selected = page == Page.Config;
        _releaseTab.ApplyTheme(_theme);
        _healthTab.ApplyTheme(_theme);
        _configTab.ApplyTheme(_theme);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.F:
                if (_configTab.Selected) _sheet.FocusSearch();
                else if (_healthTab.Selected) _health.FocusSearch();
                else _logs.FocusSearch();
                return true;
            case Keys.F5 when _healthTab.Selected:
                _health.CheckAll();
                return true;
            case Keys.Escape when _healthTab.Selected && _health.CancelOrClear():
                return true;
            case Keys.F11:
            case Keys.Escape when _fullScreenActive:
                ToggleFullScreen();
                return true;
            case Keys.Control | Keys.Tab:
                SelectPage(_releaseTab.Selected ? Page.Health : _healthTab.Selected ? Page.Config : Page.Release);
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private void ToggleFullScreen()
    {
        if (!_fullScreenActive)
        {
            _previousState = WindowState;
            _previousBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var screen = Screen.FromControl(this).Bounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _previousBounds;
            WindowState = _previousState;
        }
        _fullScreenActive = !_fullScreenActive;
        _fullScreen.Text = _fullScreenActive ? "退出全屏" : "全屏";
        _fullScreen.Glyph = _fullScreenActive ? "Minimize" : "Maximize";
        _fullScreen.ApplyTheme(_theme);
        _theme.ApplyTitleBar(this);
    }

    private void RefreshLogAndTime()
    {
        if (_progressLog?.Drain() is string progress)
        {
            if (_cts?.IsCancellationRequested != true && !_pauseRequested)
            {
                _status.Text = "      " + progress;
                _tips.SetToolTip(_status, progress);
            }
            _logs.RefreshStep(_progressLog.Current);
        }
        if (_log.HasPending || _logs.HasPendingRows) _logs.Append(_log.Drain(4096));
        var elapsed = _elapsedTime.Elapsed;
        if (_elapsedSeconds == (long)elapsed.TotalSeconds) return;
        _elapsedSeconds = (long)elapsed.TotalSeconds;
        _elapsed.Text = $@"     耗时  {elapsed:hh\:mm\:ss}";
    }

    private void CopyServerVersionToTarget()
    {
        if (!_copyServerVersion.Enabled || _serverVersion.Text is "—" or "")
            return;
        _targetVersion.Input.Text = _serverVersion.Text;
        _targetVersion.Input.Focus();
        _targetVersion.Input.SelectAll();
    }

    private void OnTargetChanged()
    {
        // 直接替换生成时允许稍后补填版本，已经绑定版本的包则需要重新生成。
        if (_prepared?.TargetVersion == null && _builtVersion.Length == 0) return;
        _builtVersion = string.Empty;
        _prepared = null;
        _published = false;
        SetStatus("目标版本已修改，请重新确认编译输出");
    }

    private void OnExtraFilesChanged()
    {
        if (_prepared == null) return;
        _prepared = null;
        _published = false;
        SetStatus("额外文件已变更，请重新生成发布包");
    }

    private void SetStatus(string message, bool failed = false)
    {
        _failed = failed;
        _status.Text = "      " + message;
        _tips.SetToolTip(_status, message);
        UpdateActions();
    }

    private void UpdateActions()
    {
        var busy = _operationGate.IsBusy;
        var available = !busy && _workspace != null;
        var paused = _resume != null;
        _environment.Enabled = !busy;
        _health.SetAvailable(available);
        _environment.Tint = _workspace == null ? _theme.Muted : _theme.ProfileColor(_workspace.Type);
        _environment.ApplyTheme(_theme);
        _check.Enabled = _connect.Enabled = _services.Enabled = _refresh.Enabled = available;
        _targetVersion.Input.ReadOnly = !available;
        _copyServerVersion.Enabled = available && _serverVersion.Text is not "—" and not "";
        _frontend.Enabled = _backend.Enabled = available;
        _build.Enabled = _generate.Enabled = available;
        _deploy.Enabled = paused || available && _prepared != null && !_published;
        _deploy.Text = paused ? "继续发版" : "执行发版";
        _build.Selected = _workspace != null && !_published && _prepared == null && _builtVersion.Length == 0;
        _generate.Selected = !_published && _prepared == null && _builtVersion.Length > 0;
        _deploy.Selected = !_published && _prepared != null;
        _build.Completed = _builtVersion.Length > 0;
        _generate.Completed = _prepared != null;
        _deploy.Completed = _published;
        if (_deploying) _progress.UpdateProgress(_completedServers, _config.Remote.EffectiveServers().Count, paused);
        _stop.Enabled = busy && _cts?.IsCancellationRequested == false && !_pauseRequested && !_updatingVersion;
        _stop.Glyph = CanPause ? "Pause" : "Square";
        _stop.Text = CanPause ? "暂停后续发布" : "停止任务";
        _stop.Tint = _stop.Enabled ? _theme.Danger : _theme.Muted;
        foreach (var button in _work.Controls.OfType<ConsoleButton>()) button.ApplyTheme(_theme);

        _stage.Text = "●  " + StageCaption();
        _stage.ForeColor = _failed ? _theme.Danger : busy || _workspace == null ? _theme.Warning : _theme.Success;
        SetImage(_status, _failed ? "CircleAlert" : paused ? "CirclePause" : busy ? "CircleDot" : "CircleCheck",
            _failed ? _theme.Danger : busy ? _theme.Accent : _theme.Success, 17);
        _status.ForeColor = _failed ? _theme.Danger : _theme.Text;
        ArrangeWindow();
    }

    private string StageCaption()
    {
        if (_workspace == null) return "未配置";
        if (_resume != null) return "已暂停";
        if (_operationGate.IsBusy) return "执行中";
        if (_failed) return "失败";
        if (_published) return "已完成";
        if (_prepared != null) return "待发版";
        return _builtVersion.Length > 0 ? "待生成" : "待编译";
    }
}
