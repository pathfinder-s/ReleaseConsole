namespace PlantUMESReleaseConsole;

internal static class ReleaseDialogUi
{
    public static void Configure(Form dialog, ConsoleTheme theme, string title, Size clientSize, Size? minimumSize = null)
    {
        dialog.Text = title;
        dialog.StartPosition = FormStartPosition.CenterParent;
        dialog.ShowInTaskbar = false;
        dialog.ShowIcon = false;
        dialog.MinimizeBox = false;
        dialog.MaximizeBox = false;
        dialog.Font = ConsoleFonts.Ui(13.5f);
        dialog.AutoScaleDimensions = new SizeF(96F, 96F);
        dialog.AutoScaleMode = AutoScaleMode.Dpi;
        dialog.ClientSize = clientSize;
        dialog.MinimumSize = minimumSize ?? new Size(610, 380);
        dialog.BackColor = theme.Window;
        dialog.ForeColor = theme.Text;
        dialog.HandleCreated += (_, _) => theme.ApplyTitleBar(dialog);
        dialog.Load += (_, _) =>
        {
            var screen = Screen.FromControl(dialog.Owner ?? dialog).WorkingArea;
            var available = Size.Subtract(screen.Size, new Size(24, 24));
            dialog.Size = new Size(Math.Min(dialog.Width, available.Width), Math.Min(dialog.Height, available.Height));
        };
    }

    public static Label Heading(string text, string icon, ConsoleTheme theme, Color? color = null)
    {
        var label = new Label
        {
            Text = text,
            UseMnemonic = false,
            Font = ConsoleFonts.Ui(14, bold: true),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 8, 0, 8),
            Padding = new Padding(26, 1, 0, 1)
        };
        var image = ConsoleIcons.Create(icon, color ?? theme.Accent, label.LogicalToDeviceUnits(18));
        label.Paint += (_, e) =>
        {
            var size = label.LogicalToDeviceUnits(18);
            e.Graphics.DrawImage(image, 0, (label.Height - size) / 2, size, size);
        };
        label.Disposed += (_, _) => image.Dispose();
        return label;
    }

    public static Button Button(string text, ConsoleTheme theme, bool primary = false)
    {
        var button = new ConsoleButton(text, "", primary ? ButtonStyle.Step : ButtonStyle.Command)
        {
            Size = new Size(primary ? 114 : 88, 34),
            Selected = primary,
            Margin = new Padding(10, 0, 0, 0)
        };
        button.ApplyTheme(theme);
        return button;
    }

    public static Control Actions(Form dialog, ConsoleTheme theme, Button confirm)
    {
        var cancel = Button("取消", theme);
        cancel.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = cancel;

        var buttons = new FlowLayoutPanel
        {
            TabIndex = 2,
            Dock = DockStyle.Bottom,
            Margin = Padding.Empty,
            Padding = new Padding(0, 13, 18, 13),
            Height = 60,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false
        };
        cancel.TabIndex = 0;
        confirm.TabIndex = 1;
        buttons.Controls.Add(confirm);
        buttons.Controls.Add(cancel);
        return buttons;
    }
}
