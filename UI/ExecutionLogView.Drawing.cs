namespace PlantUMESReleaseConsole;

internal sealed partial class ExecutionLogView
{
    private const int IconCenter = 102;
    private const int SummaryLeft = 119;
    private const int ResultLeft = 187;
    private const int CheckNameLeft = 140;
    private const int CheckResultLeft = 249;
    private const int StepGap = 7;
    private const int BuildSourceLeft = 110;
    private const int BuildMessageLeft = 154;
    private readonly Dictionary<(string Name, Color Color), Bitmap> _logIcons = new();
    private readonly Font _stepFont = ConsoleFonts.Ui(13.5f, bold: true);

    private int MessageLeft(LogEntry entry)
    {
        if (entry.Channel != LogChannel.Summary) return Px(BuildMessageLeft);
        if (entry.Kind == LogKind.ProgressItem)
        {
            var nameWidth = LayoutMessage(entry.Label).Sum(run => run.Width);
            return Math.Max(Px(CheckResultLeft), Px(CheckNameLeft + 14) + nameWidth);
        }
        return Px(entry.Label.Length == 0 ? SummaryLeft : ResultLeft);
    }

    private void MeasureEntry(object? sender, MeasureItemEventArgs e)
    {
        var step = e.Index > 0 && e.Index < _rows.Items.Count && _rows.Items[e.Index] is LogEntry { Step: not null };
        e.ItemHeight = Px(RowHeight + (step ? StepGap : 0));
    }

    private void DrawEntry(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _rows.Items[e.Index] is not LogEntry entry) return;
        var bounds = e.Bounds;
        if (entry.Step != null)
        {
            bounds.Y = bounds.Bottom - Px(RowHeight);
            bounds.Height = Px(RowHeight);
        }
        var selected = e.State.HasFlag(DrawItemState.Selected);
        using var background = new SolidBrush(selected ? _theme.Selected : _theme.Layer);
        e.Graphics.FillRectangle(background, bounds);
        Rectangle Column(int left, int width) => new(bounds.X + Px(left), bounds.Y, Px(width), bounds.Height);
        TextRenderer.DrawText(e.Graphics, entry.Time.ToString("HH:mm:ss"), _rows.Font, Column(14, 80), _theme.Secondary, TextFlags);

        if (entry.Step is { } step)
        {
            var check = entry.Kind == LogKind.CheckGroup;
            var failed = step.State == ProgressState.Failed;
            var accent = !check || step.State == ProgressState.Running;
            DrawIcon(e.Graphics, bounds, step.Icon, failed ? _theme.Danger : accent ? _theme.Accent : _theme.Secondary);
            TextRenderer.DrawText(e.Graphics, entry.Message, _stepFont, Column(SummaryLeft, ResultLeft - SummaryLeft),
                accent ? _theme.Accent : _theme.Text, TextFlags);
            TextRenderer.DrawText(e.Graphics, step.Status, _chinese, Column(ResultLeft, 440),
                failed ? _theme.Danger : step.State == ProgressState.Paused ? _theme.Warning : _theme.Secondary, TextFlags);
            return;
        }

        if (entry.Progress is { } item)
        {
            DrawSummaryMark(e.Graphics, bounds, e.Index, entry.Kind);
            var (icon, color) = item.State switch
            {
                ProgressState.Passed => ("Check", _theme.Success),
                ProgressState.Failed => ("CircleAlert", _theme.Danger),
                ProgressState.Stopped => ("Square", _theme.Warning),
                ProgressState.Paused => ("CirclePause", _theme.Warning),
                ProgressState.Info => ("Package", _theme.Secondary),
                ProgressState.Skipped => ("ChevronRight", _theme.Secondary),
                ProgressState.Restored => ("RotateCw", _theme.Warning),
                _ => ("CircleDot", _theme.Accent)
            };
            DrawIcon(e.Graphics, bounds, icon, color, SummaryLeft + 6);
            var textColor = item.State == ProgressState.Passed ? _theme.Text : color;
            DrawMessage(e.Graphics, bounds, Px(CheckNameLeft), entry.Label, textColor);
            DrawMessage(e.Graphics, bounds, MessageLeft(entry), entry.DisplayMessage,
                item.State == ProgressState.Info ? _theme.Text : textColor);
            return;
        }

        if (entry.Channel == LogChannel.Summary)
        {
            DrawSummaryMark(e.Graphics, bounds, e.Index, entry.Kind);
            if (entry.Label.Length > 0)
                TextRenderer.DrawText(e.Graphics, entry.Label, _chinese, Column(SummaryLeft, ResultLeft - SummaryLeft), _theme.Secondary, TextFlags);
        }
        else
        {
            var frontend = entry.Channel == LogChannel.Frontend;
            using var marker = new SolidBrush(frontend ? _theme.Frontend : _theme.Warning);
            e.Graphics.FillEllipse(marker, bounds.X + Px(97), bounds.Y + bounds.Height / 2 - Px(2), Px(5), Px(5));
            TextRenderer.DrawText(e.Graphics, frontend ? "前端" : "后端", _chinese,
                Column(BuildSourceLeft, BuildMessageLeft - BuildSourceLeft), _theme.Secondary, TextFlags);
        }

        var ink = entry.Kind == LogKind.Error || entry.Message.Contains("失败") ? _theme.Danger : _theme.Text;
        DrawMessage(e.Graphics, bounds, MessageLeft(entry), entry.Message, ink);
    }

    private void DrawMessage(Graphics graphics, Rectangle bounds, int offset, string text, Color ink)
    {
        var message = new Rectangle(bounds.X + offset, bounds.Y, 0, bounds.Height);
        foreach (var run in LayoutMessage(text))
        {
            message.Width = run.Width + 2;
            TextRenderer.DrawText(graphics, text.AsSpan(run.Start, run.Length), run.Font, message, ink, TextFlags);
            message.X += run.Width;
        }
    }

    private void DrawSummaryMark(Graphics graphics, Rectangle bounds, int index, LogKind kind)
    {
        switch (kind)
        {
            case LogKind.Preparation:
                DrawIcon(graphics, bounds, "Server", _theme.Secondary);
                break;
            case LogKind.Error:
                DrawIcon(graphics, bounds, "CircleAlert", _theme.Danger);
                break;
            default:
            {
                // 筛选后相邻的明细可能属于不同步骤，此时不连线。
                if (_term.Length != 0) return;
                var next = index + 1;
                var continues = next < _rows.Items.Count && _rows.Items[next] is LogEntry { Step: null } following &&
                    following.Kind == kind;
                var x = bounds.Left + Px(IconCenter);
                var y = continues ? bounds.Bottom : bounds.Top + bounds.Height / 2;
                using var pen = new Pen(Color.FromArgb(70, _theme.Accent), Px(1));
                graphics.DrawLine(pen, x, bounds.Top, x, y);
                if (!continues) graphics.DrawLine(pen, x, y, x + Px(8), y);
                break;
            }
        }
    }

    private void DrawIcon(Graphics graphics, Rectangle bounds, string name, Color color, int center = IconCenter)
    {
        if (!_logIcons.TryGetValue((name, color), out var image))
        {
            image = ConsoleIcons.Create(name, color, Px(16));
            _logIcons.Add((name, color), image);
        }
        graphics.DrawImageUnscaled(image, bounds.Left + Px(center) - image.Width / 2,
            bounds.Top + (bounds.Height - image.Height) / 2);
    }

    private void ClearLogIcons()
    {
        foreach (var image in _logIcons.Values) image.Dispose();
        _logIcons.Clear();
    }
}
