namespace PlantUMESReleaseConsole;

internal sealed class ServerProgress : Control
{
    private int _total;
    private int _completed;
    private bool _paused;

    public ConsoleTheme Theme { get; set; } = ConsoleTheme.Dark;

    public void UpdateProgress(int completed, int total, bool paused)
    {
        _completed = completed;
        _total = total;
        _paused = paused;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_total == 0) return;
        var step = (float)Width / _total;
        var gap = Math.Min(step / 4, LogicalToDeviceUnits(4));
        using var complete = new SolidBrush(Theme.Success);
        using var active = new SolidBrush(Theme.Accent);
        using var pending = new SolidBrush(Theme.StrongStroke);
        for (var i = 0; i < _total; i++)
        {
            var brush = i < _completed ? complete : i == _completed && !_paused ? active : pending;
            e.Graphics.FillRectangle(brush, i * step, 0, step - gap, Height);
        }
    }
}
