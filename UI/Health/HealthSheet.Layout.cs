namespace PlantUMESReleaseConsole;

internal sealed partial class HealthSheet
{
    private void RefreshSheet()
    {
        var visible = VisibleTargets().ToArray();
        if (_selected != null && !visible.Contains(_selected)) _selected = null;
        var limits = _plan?.Thresholds ?? new HealthThresholds();
        foreach (var (group, panel) in _groups)
        {
            var shown = visible.Where(n => n.Group == group).ToArray();
            var count = _plan?.Targets.Count(n => n.Group == group) ?? 0;
            var source = group switch
            {
                HealthGroup.MESAP when _plan != null => _plan.UsesRelease ? "来自发版配置" : "独立清单",
                HealthGroup.DB => _plan?.Targets.FirstOrDefault(t => t.Database != null)?.Database?.Provider ?? "",
                _ => ""
            };
            panel.Display(shown, count, source, limits, _results, _pending, _selected);
        }
        var db = visible.FirstOrDefault(n => n.Group == HealthGroup.DB);
        var result = db == null ? null : _results.GetValueOrDefault(db);
        var term = db != null && !Matches(db) ? _search.Input.Text.Trim() : "";
        var message = db == null ? "无匹配的数据库" : _pending.Contains(db) ? "正在检查数据库…" :
            result?.State.Text ?? "检查数据库后显示详细结果";
        _database.Display(result?.Database, limits, term, _issues.Checked, message);
        var levels = _results.Values.Select(r => r.Level(limits)).ToArray();
        _status.ForeColor = _plan == null ? _theme.Warning : _theme.Secondary;
        _status.Text = levels.Length == 0 ? _message :
            $"{_message}　正常 {levels.Count(l => l == HealthLevel.Normal)}　预警 {levels.Count(l => l == HealthLevel.Warning)}" +
            $"　异常 {levels.Count(l => l == HealthLevel.Error)}　未知 {levels.Count(l => l == HealthLevel.Unknown)}";
        UpdateActions();
        Arrange();
    }

    private void Arrange()
    {
        if (_arranging || !Visible || Width == 0 || Height == 0) return;
        _arranging = true;
        _viewport.SuspendLayout();
        try
        {
            int Px(int size) => LogicalToDeviceUnits(size);
            var gap = Px(10);
            _all.SetBounds(0, 0, Px(115), Px(34));
            _retry.SetBounds(_all.Right + Px(7), 0, Px(104), Px(34));
            _copy.SetBounds(_retry.Right + Px(7), 0, Px(104), Px(34));
            var searchWidth = Math.Clamp(Width / 6, Px(178), Px(320));
            _search.SetBounds(Width - searchWidth, Px(1), searchWidth, Px(31));
            _issues.SetBounds(_search.Left - Px(145), 0, Px(142), Px(34));
            _status.SetBounds(Px(3), Height - Px(28), Width - Px(6), Px(28));
            _viewport.SetBounds(0, _all.Bottom + gap, Width, Math.Max(1, _status.Top - _all.Bottom - gap));
            var offset = _viewport.AutoScrollPosition;
            var width = Width - SystemInformation.VerticalScrollBarWidth;
            var wide = width >= Px(1210);
            // 上限按内容设定。宽屏剩余空间留给数据库，不拉开授权列。
            var servicesWidth = Math.Min(Px(815), wide ? Math.Clamp(width * 54 / 100, Px(680), width - Px(530)) : width);
            var dbWidth = wide && !_database.Expanded ? width - servicesWidth - gap : width;
            var dbX = wide && !_database.Expanded ? servicesWidth + gap : 0;
            var y = 0;
            foreach (var group in new[] { HealthGroup.Admin, HealthGroup.RavenCast, HealthGroup.MESAP })
            {
                var panel = _groups[group];
                panel.Visible = !_database.Expanded;
                if (_database.Expanded) continue;
                var h = panel.Arrange(servicesWidth, group == HealthGroup.MESAP ? 12 : 4);
                panel.SetBounds(offset.X, offset.Y + y, servicesWidth, h);
                y += h + gap;
            }

            var dbPanel = _groups[HealthGroup.DB];
            var dbY = wide ? 0 : y;
            var header = dbPanel.Arrange(dbWidth, 1);
            dbPanel.SetBounds(offset.X + dbX, offset.Y + dbY, dbWidth, header);
            dbY += header + gap;
            _database.Visible = !dbPanel.Collapsed;
            if (!dbPanel.Collapsed)
            {
                var available = _viewport.Height - dbY;
                var h = Math.Max(Px(370), available);
                _database.SetBounds(offset.X + dbX, offset.Y + dbY, dbWidth, h);
                _database.Arrange(dbWidth, h);
                dbY += h;
            }
            _viewport.AutoScrollMinSize = new Size(0, Math.Max(y - gap, dbY));
        }
        finally
        {
            _viewport.ResumeLayout();
            _arranging = false;
        }
        UpdateActions();
    }
}
