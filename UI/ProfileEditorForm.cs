namespace PlantUMESReleaseConsole;

internal sealed class ProfileEditorForm : Form
{
    public ReleaseWorkspace? Saved { get; private set; }

    public ProfileEditorForm(ConsoleTheme theme, ReleaseProfileStore store, ReleaseWorkspace? profile)
    {
        SuspendLayout();
        var create = profile == null;
        ReleaseDialogUi.Configure(this, theme, create ? "新增环境" : "编辑环境", new Size(430, 210), new Size(390, 225));
        var id = new ConsoleTextField("例如 uat") { Bounds = new Rectangle(110, 17, 296, 34) };
        var name = new ConsoleTextField("例如 验收环境") { Bounds = new Rectangle(110, 62, 296, 34) };
        var types = new FlowLayoutPanel
        {
            Bounds = new Rectangle(110, 108, 302, 36),
            WrapContents = false,
            AccessibleName = "环境类型",
            TabIndex = 2
        };
        var options = Enum.GetValues<ProfileType>().Select(type => TypeButton(type, theme)).ToArray();
        types.Controls.AddRange(options);
        void SelectType(ProfileType type) => options.Single(b => b.Tag is ProfileType value && value == type).Checked = true;
        SelectType(profile?.Type ?? ProfileType.DEV);
        id.Input.Text = profile?.ProfileId ?? "";
        id.Input.MaxLength = 64;
        id.Input.ReadOnly = !create;
        id.Input.AccessibleName = "环境标识";
        name.Input.Text = profile?.DisplayName ?? "";
        name.Input.AccessibleName = "环境名称";
        name.Input.MaxLength = 24;
        foreach (var field in new[] { id, name })
        {
            field.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            field.Input.Font = ConsoleFonts.Ui(14);
            field.ApplyTheme(theme);
        }
        if (create) id.Input.Leave += (_, _) =>
        {
            var code = id.Input.Text.Trim().ToLowerInvariant();
            if (code is "dev" or "test" or "sit" or "uat" or "prod" or "prd" or "production")
                SelectType(ReleaseWorkspace.InferType(code));
        };
        var confirm = ReleaseDialogUi.Button(create ? "创建模板" : "保存", theme, primary: true);
        confirm.Click += (_, _) =>
        {
            try
            {
                var type = (ProfileType)options.Single(b => b.Checked).Tag!;
                Saved = store.SaveProfile(id.Input.Text, name.Input.Text, type, create);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                MessageBox.Show(this, ex is InvalidDataException ? ex.Message : "保存失败，请检查环境目录和 profiles.json。", Text);
            }
        };
        Controls.AddRange([id, name, types, Caption("环境标识", 17), Caption("环境名称", 62), Caption("环境类型", 107),
            ReleaseDialogUi.Actions(this, theme, confirm)]);
        AcceptButton = confirm;
        Load += (_, _) => (create ? id : name).Input.Focus();
        ResumeLayout();
    }

    private static RadioButton TypeButton(ProfileType type, ConsoleTheme theme)
    {
        var color = theme.ProfileColor(type);
        var button = new RadioButton
        {
            Appearance = Appearance.Button,
            FlatStyle = FlatStyle.Flat,
            Text = type.ToString(),
            Tag = type,
            TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(56, 31),
            ForeColor = color,
            Margin = new Padding(0, 0, 4, 0),
            Font = ConsoleFonts.Latin(13, semibold: true),
            BackColor = theme.Control,
            Cursor = Cursors.Hand
        };
        button.FlatAppearance.CheckedBackColor = color;
        button.FlatAppearance.MouseOverBackColor = theme.Hover;
        button.FlatAppearance.BorderColor = theme.StrongStroke;
        button.CheckedChanged += (_, _) =>
        {
            button.ForeColor = button.Checked ? theme.Window : color;
            button.FlatAppearance.MouseOverBackColor = button.Checked ? color : theme.Hover;
        };
        return button;
    }

    private static Label Caption(string label, int y) => new()
    {
        Text = label,
        Bounds = new Rectangle(21, y, 88, 34),
        TextAlign = ContentAlignment.MiddleLeft
    };
}

internal sealed class ProfileSwitchForm : Form
{
    public ProfileSwitchForm(ConsoleTheme theme, ReleaseWorkspace? current, ReleaseWorkspace target, ReleaseConfig config)
    {
        SuspendLayout();
        var reload = current?.ProfileId == target.ProfileId;
        var title = reload ? "重新加载配置" : target.IsProduction ? "切换到生产环境" : "切换环境";
        ReleaseDialogUi.Configure(this, theme, title, new Size(436, 154), new Size(380, 190));
        var caption = reload || current == null ? target.Caption : $"{current.Caption}   →   {target.Caption}";
        var heading = new Label
        {
            Text = caption,
            UseMnemonic = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = ConsoleFonts.Ui(15, bold: true),
            ForeColor = theme.ProfileColor(target.Type),
            Bounds = new Rectangle(18, 12, 400, 34),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right
        };
        var detail = new Label
        {
            Text = $"{target.Type}　·　{ProfileStatus.ServerCount(config)} 台服务器　·　{ConfigurationDisplay.Identifier(config.Database.Database)}",
            ForeColor = theme.Secondary,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Bounds = new Rectangle(18, 44, 400, 29),
            Anchor = heading.Anchor
        };
        var confirm = ReleaseDialogUi.Button(reload ? "重新加载" : "切换", theme, primary: true);
        confirm.DialogResult = DialogResult.OK;
        Controls.AddRange([heading, detail, ReleaseDialogUi.Actions(this, theme, confirm)]);
        AcceptButton = CancelButton;
        Load += (_, _) => ActiveControl = (Control?)CancelButton;
        ResumeLayout();
    }
}
