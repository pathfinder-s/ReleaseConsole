using System.Drawing.Drawing2D;

namespace PlantUMESReleaseConsole;

internal class ConsolePanel : Panel
{
    private ConsoleTheme _theme = ConsoleTheme.Dark;

    public ConsolePanel()
    {
        DoubleBuffered = true;
    }

    public int Divider { get; set; }

    public virtual void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        BackColor = theme.Layer;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(_theme.Stroke);
        using var border = RoundedBorder(ClientSize, LogicalToDeviceUnits(8));
        using var surface = new SolidBrush(_theme.Layer);
        e.Graphics.Clear(_theme.Window);
        e.Graphics.FillPath(surface, border);
        e.Graphics.DrawPath(pen, border);
        if (Divider > 0) e.Graphics.DrawLine(pen, 1, Divider, Width - 2, Divider);
    }

    public static GraphicsPath RoundedBorder(Size size, int radius)
    {
        var diameter = Math.Max(1, Math.Min(2 * radius, Math.Min(size.Width, size.Height) - 1));
        var right = size.Width - diameter - 1;
        var bottom = size.Height - diameter - 1;
        var path = new GraphicsPath();
        path.AddArc(0, 0, diameter, diameter, 180, 90);
        path.AddArc(right, 0, diameter, diameter, 270, 90);
        path.AddArc(right, bottom, diameter, diameter, 0, 90);
        path.AddArc(0, bottom, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal enum ButtonStyle { Command, Plain, Tab, Step, Environment, Drop }

internal sealed class ConsoleButton : Button
{
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    private Bitmap? _icon;
    private bool _hover;
    private float _textSize;
    private Font? _detailFont;

    public ConsoleButton(string text, string icon, ButtonStyle style = ButtonStyle.Command)
    {
        Text = text;
        Glyph = icon;
        Style = style;
        Cursor = Cursors.Hand;
        UseMnemonic = false;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        DoubleBuffered = true;
        UseVisualStyleBackColor = false;
        SetTextSize(13.5f);
    }

    public ButtonStyle Style { get; }
    public string Glyph { get; set; }
    public string Detail { get; set; } = string.Empty;
    public bool Selected { get; set; }
    public bool Completed { get; set; }
    public Color? Tint { get; set; }
    public bool HasFiles { get; set; }

    public void SetTextSize(float pixels, float? detailPixels = null)
    {
        _textSize = pixels;
        _detailFont = detailPixels.HasValue ? ConsoleFonts.Ui(detailPixels.Value) : null;
        UpdateFont();
    }

    private void UpdateFont()
    {
        Font = ConsoleFonts.Ui(_textSize, bold: Selected && Style is ButtonStyle.Step or ButtonStyle.Tab);
    }

    public void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        UpdateFont();
        var primary = Style == ButtonStyle.Step && Selected;
        var foreground = primary ? theme.OnAccent : theme.Text;
        var color = Style == ButtonStyle.Tab && Selected ? theme.Accent :
            Completed ? theme.Success : Tint ?? foreground;
        if (Style == ButtonStyle.Environment) color = theme.Secondary;
        _icon?.Dispose();
        _icon = Glyph.Length == 0 ? null : ConsoleIcons.Create(Glyph, color, Px(Style == ButtonStyle.Environment ? 14 : 17));
        ForeColor = foreground;
        Invalidate();
    }

    private int Px(int value) => LogicalToDeviceUnits(value);

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var theme = _theme;
        var primary = Style == ButtonStyle.Step && Selected;
        var filled = Style is ButtonStyle.Command or ButtonStyle.Step || HasFiles;
        var background = Parent?.BackColor ?? theme.Window;
        var fill = primary ? theme.Accent : _hover && Enabled ? theme.Hover : filled ? theme.Control : background;
        g.Clear(background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var box = ConsolePanel.RoundedBorder(ClientSize, Px(5));
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, box);
        if (!primary && (filled || Style == ButtonStyle.Drop))
        {
            using var pen = new Pen(theme.StrongStroke);
            if (Style == ButtonStyle.Drop && !HasFiles)
            {
                pen.DashStyle = DashStyle.Dash;
                pen.Color = _hover ? theme.Accent : theme.Muted;
            }
            g.DrawPath(pen, box);
        }

        if (Style == ButtonStyle.Tab && Selected)
        {
            using var underline = new SolidBrush(theme.Accent);
            g.FillRectangle(underline, Width / 4, Height - Px(4), Width / 2, Px(3));
        }

        var textColor = !Enabled && !primary && Style != ButtonStyle.Environment ? theme.Muted :
            Style == ButtonStyle.Tab && !Selected ? theme.Secondary : ForeColor;
        if (Style == ButtonStyle.Environment)
        {
            using var dot = new SolidBrush(Tint ?? theme.Warning);
            g.FillEllipse(dot, Px(7), Height / 2 - Px(4), Px(8), Px(8));
            if (_icon != null) g.DrawImageUnscaled(_icon, Width - Px(20), (Height - _icon.Height) / 2);
            var right = Width - Px(24);
            var left = Px(22);
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            var maxWidth = right - left - (Detail.Length == 0 ? 0 : Measure(Detail) + Px(8));
            var labelWidth = Math.Clamp(Measure(Text), 0, Math.Max(0, maxWidth));
            TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, labelWidth, Height), textColor, flags);
            if (Detail.Length > 0)
                TextRenderer.DrawText(g, Detail, Font, Rectangle.FromLTRB(left + labelWidth + Px(8), 0, right, Height), Tint ?? textColor, flags);
        }
        else
        {
            var glyphWidth = (_icon?.Width ?? 0) + (_icon != null && Text.Length > 0 ? Px(7) : 0);
            var textWidth = Measure(Text) + (Detail.Length == 0 ? 0 : Measure(Detail, _detailFont) + Px(9));
            int x = Math.Max(Px(5), (Width - glyphWidth - textWidth) / 2);
            if (_icon != null)
            {
                var y = (Height - _icon.Height) / 2;
                if (Enabled || primary) g.DrawImageUnscaled(_icon, x, y);
                else ControlPaint.DrawImageDisabled(g, _icon, x, y, fill);
            }
            DrawCaption(g, x + glyphWidth, Width - Px(4), textColor);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3), textColor, fill);
    }

    private int Measure(string text, Font? font = null) =>
        TextRenderer.MeasureText(text, font ?? Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;

    private void DrawCaption(Graphics g, int left, int right, Color color)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        var stacked = Style == ButtonStyle.Drop && (HasFiles || Measure(Text) + Measure(Detail, _detailFont) + Px(9) > right - left);
        var row = Rectangle.FromLTRB(left, 0, right, stacked ? Height / 2 : Height);
        TextRenderer.DrawText(g, Text, Font, row, color, flags);
        if (Detail.Length == 0) return;
        row = Rectangle.FromLTRB(stacked ? left : left + Measure(Text) + Px(9), stacked ? Height / 2 : 0, right, Height);
        if (row.Width > 0) TextRenderer.DrawText(g, Detail, _detailFont ?? Font, row, _theme.Secondary, flags);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _icon?.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class ConsoleTextField : UserControl
{
    private readonly bool _search;
    private ConsoleTheme _theme = ConsoleTheme.Dark;
    private Bitmap? _icon;

    public ConsoleTextField(string placeholder, bool search = false)
    {
        _search = search;
        DoubleBuffered = true;
        Input = new TextBox
        {
            BackColor = _theme.Control,
            ForeColor = _theme.Text,
            BorderStyle = BorderStyle.None,
            Font = search ? ConsoleFonts.Ui(13) : ConsoleFonts.Version(15.5f),
            PlaceholderText = placeholder,
            AccessibleName = placeholder
        };
        Input.GotFocus += (_, _) => Invalidate();
        Input.LostFocus += (_, _) => Invalidate();
        Controls.Add(Input);
    }

    public TextBox Input { get; }

    public void ApplyTheme(ConsoleTheme theme)
    {
        _theme = theme;
        Input.BackColor = theme.Control;
        Input.ForeColor = theme.Text;
        _icon?.Dispose();
        if (_search) _icon = ConsoleIcons.Create("Search", theme.Secondary, LogicalToDeviceUnits(15));
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Input == null) return;
        var x = LogicalToDeviceUnits(_search ? 30 : 10);
        var end = LogicalToDeviceUnits(_search && Width > LogicalToDeviceUnits(185) ? 52 : 8);
        Input.SetBounds(x, (Height - Input.PreferredHeight) / 2, Math.Max(1, Width - x - end), Input.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? _theme.Layer);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var box = ConsolePanel.RoundedBorder(ClientSize, LogicalToDeviceUnits(5));
        using var fill = new SolidBrush(_theme.Control);
        using var pen = new Pen(_theme.StrongStroke);
        g.FillPath(fill, box);
        g.DrawPath(pen, box);
        if (Input.Focused || !_search)
        {
            pen.Color = _theme.Accent;
            pen.Width = LogicalToDeviceUnits(2);
            g.DrawLine(pen, 3, Height - 1, Width - 3, Height - 1);
        }
        if (_icon != null) g.DrawImageUnscaled(_icon, LogicalToDeviceUnits(8), (Height - _icon.Height) / 2);
        if (_search && Width > LogicalToDeviceUnits(185))
        {
            var hint = new Rectangle(Input.Right, 0, Width - Input.Right, Height);
            TextRenderer.DrawText(g, "Ctrl+F", ConsoleFonts.Latin(11), hint, _theme.Secondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _icon?.Dispose();
        base.Dispose(disposing);
    }
}
