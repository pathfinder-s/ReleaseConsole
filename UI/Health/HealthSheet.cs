using System.Text.Json;

namespace PlantUMESReleaseConsole;

internal sealed partial class HealthSheet : UserControl
{
    private readonly ConsoleButton _all = new("全部检查", "ClipboardCheck", ButtonStyle.Step);
    private readonly ConsoleButton _retry = new("复查所选", "RotateCw");
    private readonly ConsoleButton _copy = new("复制结果", "Copy");
    private readonly CheckBox _issues = new() { Text = "仅看异常和预警", AutoSize = false, UseVisualStyleBackColor = false };
    private readonly ConsoleTextField _search = new("节点、IP、表名", search: true);
    private readonly Label _status = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Panel _viewport = new() { AutoScroll = true };
    private readonly Dictionary<HealthGroup, HealthGroupPanel> _groups =
        Enum.GetValues<HealthGroup>().ToDictionary(group => group, group => new HealthGroupPanel(group));
    private readonly DatabasePanel _database = new();
    private readonly Dictionary<HealthTarget, HealthResult> _results = new();
    private readonly HashSet<HealthTarget> _pending = [];
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    private HealthPlan? _plan;
    private HealthTarget? _selected;
    private CancellationTokenSource? _running;
    private bool _available;
    private bool _arranging;
    private int _total;
    private string _message = "";

    public event Action<IReadOnlyList<HealthTarget>>? CheckRequested;
    internal IReadOnlyList<HealthTarget> Targets => _plan?.Targets ?? [];

    public HealthSheet()
    {
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        Font = ConsoleFonts.Ui(13);
        Controls.AddRange([_all, _retry, _copy, _issues, _search, _status, _viewport]);
        foreach (var (group, panel) in _groups)
        {
            _viewport.Controls.Add(panel);
            panel.Check += () => Request(n => n.Group == group);
            panel.Resized += Arrange;
            panel.Pick += SelectTarget;
            panel.Inspect += Inspect;
        }
        _viewport.Controls.Add(_database);
        _database.LayoutChanged += Arrange;
        _database.Zoom += () =>
        {
            _database.SetExpanded(!_database.Expanded);
            _viewport.AutoScrollPosition = Point.Empty;
            Arrange();
        };
        _all.Click += (_, _) =>
        {
            if (_running != null) CancelOrClear();
            else CheckAll();
        };
        _retry.Click += (_, _) => Request(n => n == _selected);
        _copy.Click += (_, _) => CopyResults();
        _search.Input.TextChanged += (_, _) => Filter();
        _issues.CheckedChanged += (_, _) => Filter();
        SizeChanged += (_, _) => Arrange();
        VisibleChanged += (_, _) => { if (Visible) Arrange(); };
        ApplyTheme(_theme);
    }

    public void Bind(ReleaseWorkspace workspace, ReleaseConfig config)
    {
        Clear();
        try
        {
            _plan = HealthConfig.Load(workspace, config);
            _message = File.Exists(workspace.HealthConfigPath) ? "点击“全部检查”开始" :
                "未找到 health.config，使用当前环境的 MESAP 和数据库配置";
        }
        catch (JsonException ex)
        {
            _message = $"health.config 格式有误，请检查第 {ex.LineNumber + 1} 行";
        }
        catch (InvalidDataException ex) { _message = "health.config　" + ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _message = "health.config 读取失败，请检查文件和访问权限";
        }
        RefreshSheet();
    }

    public void Clear()
    {
        _plan = null;
        _selected = null;
        _message = "";
        _results.Clear();
        _pending.Clear();
        _database.SetExpanded(false);
        _issues.Checked = false;
        _search.Input.Clear();
        _viewport.AutoScrollPosition = Point.Empty;
        foreach (var panel in _groups.Values) panel.Expand();
        RefreshSheet();
    }

    public void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        BackColor = _viewport.BackColor = _issues.BackColor = theme.Window;
        ForeColor = _issues.ForeColor = theme.Text;
        _status.ForeColor = theme.Secondary;
        _search.ApplyTheme(theme);
        foreach (var panel in _groups.Values) panel.ApplyTheme(theme);
        _database.ApplyTheme(theme);
        RefreshSheet();
    }

    public void FocusSearch()
    {
        _search.Input.Focus();
        _search.Input.SelectAll();
    }

    public void SetAvailable(bool available)
    {
        _available = available;
        UpdateActions();
    }

    private void UpdateActions()
    {
        var ready = _available && _plan != null && _running == null;
        _all.Enabled = ready || _running is { IsCancellationRequested: false };
        _all.Selected = ready;
        _all.Text = _running != null ? "停止检查" : _database.Expanded ? "检查数据库" : "全部检查";
        _all.Glyph = _running != null ? "Square" : "ClipboardCheck";
        _all.Tint = _running != null ? _theme.Danger : null;
        _retry.Enabled = ready && _selected != null && (!_database.Expanded || _selected.Group == HealthGroup.DB);
        _copy.Enabled = _running == null && VisibleTargets().Any(_results.ContainsKey);
        foreach (var panel in _groups.Values) panel.EnableCheck(ready);
        foreach (var button in new[] { _all, _retry, _copy }) button.ApplyTheme(_theme);
    }

    public void CheckAll() => Request(n => !_database.Expanded || n.Group == HealthGroup.DB);

    private void Request(Func<HealthTarget, bool> include)
    {
        if (_available && _running == null && _plan != null)
            CheckRequested?.Invoke(Targets.Where(include).ToArray());
    }

    public bool CancelOrClear()
    {
        if (_running != null)
        {
            _running.Cancel();
            _status.Text = "正在停止检查";
            UpdateActions();
        }
        else if (_search.Input.TextLength != 0) _search.Input.Clear();
        else if (_database.Expanded)
        {
            _database.SetExpanded(false);
            Arrange();
        }
        else return false;
        return true;
    }

    public void Start(IReadOnlyList<HealthTarget> targets, CancellationTokenSource source)
    {
        _running = source;
        _total = targets.Count;
        foreach (var node in targets)
        {
            _results.Remove(node);
            _pending.Add(node);
        }
        _message = $"正在检查　0 / {_total}";
        RefreshSheet();
    }

    public void Report(HealthTarget target, HealthResult result)
    {
        _results[target] = result;
        _pending.Remove(target);
        _message = $"正在检查　{_total - _pending.Count} / {_total}";
        RefreshSheet();
    }

    public void Finish()
    {
        _message = _running?.IsCancellationRequested == true ? $"已停止　完成 {_total - _pending.Count} / {_total}" :
            $"检查完成　{DateTime.Now:HH:mm:ss}";
        _running = null;
        _pending.Clear();
        RefreshSheet();
    }

    private void Filter()
    {
        _viewport.AutoScrollPosition = Point.Empty;
        foreach (var panel in _groups.Values) panel.Expand();
        RefreshSheet();
    }

    private bool Matches(HealthTarget n)
    {
        var term = _search.Input.Text.Trim();
        return term.Length == 0 || $"{n.Group} {n.Name} {n.Host} {n.Service}".Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<HealthTarget> VisibleTargets()
    {
        if (_plan == null) yield break;
        foreach (var target in _plan.Targets)
        {
            if (_database.Expanded && target.Group != HealthGroup.DB) continue;
            _results.TryGetValue(target, out var result);
            if (_issues.Checked && !_pending.Contains(target) && !(result?.Level(_plan.Thresholds) >= HealthLevel.Unknown)) continue;
            if (Matches(target) || target.Database != null &&
                HealthText.Details(target, result).Contains(_search.Input.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                yield return target;
        }
    }

    private void SelectTarget(HealthTarget target)
    {
        _selected = target;
        foreach (var (group, panel) in _groups)
            if (group != target.Group) panel.ClearSelection();
        UpdateActions();
    }

    private void Inspect(HealthTarget node)
    {
        SelectTarget(node);
        using var dialog = new Form();
        ReleaseDialogUi.Configure(dialog, _theme, "检查详情", new Size(620, 410));
        var text = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
            Font = ConsoleFonts.Ui(14), BackColor = _theme.Layer, ForeColor = _theme.Text,
            ScrollBars = ScrollBars.Vertical, Text = HealthText.Details(node, _results.GetValueOrDefault(node))
        };
        dialog.Padding = new Padding(16);
        dialog.Controls.Add(text);
        var close = ReleaseDialogUi.Button("关闭", _theme);
        close.Dock = DockStyle.Bottom;
        close.DialogResult = DialogResult.Cancel;
        dialog.Controls.Add(close);
        dialog.CancelButton = close;
        dialog.ShowDialog(this);
    }

    private void CopyResults()
    {
        var entries = VisibleTargets().Where(_results.ContainsKey).Select(n => HealthText.Details(n, _results[n]));
        var text = string.Join(Environment.NewLine + Environment.NewLine, entries);
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
            _status.Text = "已复制当前筛选的节点结果";
        }
        catch (System.Runtime.InteropServices.ExternalException) { _status.Text = "剪贴板正被占用，请重试"; }
    }
}
