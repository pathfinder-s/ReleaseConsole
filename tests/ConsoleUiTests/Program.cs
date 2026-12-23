using System.Diagnostics;
using System.Reflection;
using PlantUMESReleaseConsole;

namespace ConsoleUiTests;

internal static partial class Program
{
    private const string PrivateValue = "ui-test-must-not-appear";

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(args.Contains("--96dpi") ? HighDpiMode.DpiUnaware : HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var root = Directory.CreateTempSubdirectory("PlantUMES-ConsoleUi-");
        try
        {
            var profiles = new ReleaseProfileStore(root.FullName);
            WriteProfile(profiles.ConfigDirectory, "prd", 7);
            WriteProfile(profiles.ConfigDirectory, "uat", 1);
            profiles.SaveActive("prd");
            CheckHealthRules(profiles.ReadActive());
            CheckProfileManager(profiles);
            CheckConfirmation(profiles.ReadActive());
            CheckForm(profiles, root.FullName);
            CheckLogRouting(root.FullName);
            Console.WriteLine("ConsoleUiTests passed");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void CheckProfileManager(ReleaseProfileStore profiles)
    {
        using var manager = new ProfileManagerForm(ConsoleTheme.Dark, profiles, "prd", _ => { })
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-12000, -12000),
            Opacity = 0, ShowInTaskbar = false
        };
        manager.Show();
        Button Action(string label) => Descendants(manager).OfType<Button>().Single(b => b.Text == label);
        Check(!Action("切换").Enabled && manager.Selection?.IsProduction == true, "active profile cannot switch to itself");
        manager.BeginInvoke(() =>
        {
            var editor = Application.OpenForms.OfType<ProfileEditorForm>().Single();
            var inputs = Descendants(editor).OfType<TextBox>().ToArray();
            inputs.Single(t => t.AccessibleName == "环境标识").Text = "QA";
            inputs.Single(t => t.AccessibleName == "环境名称").Text = "测试环境";
            var types = Descendants(editor).OfType<RadioButton>().ToArray();
            Check(string.Join(",", types.Select(b => b.Text)) == "DEV,TEST,SIT,UAT,PROD", "five profile types");
            types.Single(b => b.Text == "TEST").PerformClick();
            Descendants(editor).OfType<Button>().Single(b => b.Text == "创建模板").PerformClick();
        });
        Action("新增环境").PerformClick();
        var qa = manager.Selection!;
        Check(qa.ProfileId == "qa" && qa.DisplayName == "测试环境" && qa.Type == ProfileType.TEST, "create from dialog");
        Check(!Action("切换").Enabled && ProfileStatus.Read(qa).Problem != null, "blank profile unavailable");
        Check(qa.LoadConfig().Database.Password == "" && qa.LoadConfig().Remote.Servers.Single().Ssh.Host == "", "blank templates");
        Check(profiles.ReadActive().ProfileId == "prd", "create keeps selection");
        try
        {
            profiles.SaveProfile("qa", "重名", ProfileType.PROD, create: true);
            throw new Exception("duplicate accepted");
        }
        catch (InvalidDataException) { }
        profiles.SaveProfile("qa", "二厂", ProfileType.PROD, create: false);
        profiles.SaveActive("prd");
        var edited = profiles.ListProfiles().Single(p => p.ProfileId == "qa");
        Check(edited.DisplayName == "二厂" && edited.IsProduction, "switch preserves metadata");
        manager.Close();
    }

    private static void CheckConfirmation(ReleaseWorkspace profile)
    {
        var config = profile.LoadConfig();
        var log = new ReleaseLog(profile.LogDirectory, config);
        log.Detail($"诊断信息 {PrivateValue}");
        Check(!log.HasPending, "disk diagnostics do not queue UI updates");
        log.Summary($"provider error {PrivateValue}");
        Check(!log.Drain().Any(entry => entry.Message.Contains(PrivateValue)), "display filter");
        Check(!Directory.GetFiles(profile.LogDirectory).Any(path => File.ReadAllText(path).Contains(PrivateValue)), "disk filter");
        var pipeline = new ReleasePipeline(config, log.Summary, workspace: profile);
        pipeline.SetTargetVersion("PLU_V1.9.10");
        foreach (var completed in new[] { 0, 4, 6 })
        {
            using var dialog = new DeployConfirmationForm(ConsoleTheme.Dark, profile, config, pipeline,
                "PLU_V1.9.9", completed);
            var controls = Descendants(dialog).ToArray();
            var servers = controls.OfType<DataGridView>().Single();
            Check(servers.Columns.Count == 2 && controls.Any(c => c.Text.Contains("PLU_V1.9.9   →   PLU_V1.9.10")), "deployment version change");
            Check(!controls.Any(c => c.Text == "发布内容" || c.Text.Contains("前端 ZIP")), "no package footer");
            Check(!controls.Any(c => c.Text is "版本数据库" or "逐台部署" or "备份目录"), "configuration details excluded");
            Check(servers.Rows.Count == 7 - completed, "remaining server scope");
            Check((string?)servers.Rows[0].Cells[0].Value == $"MES-prd-{completed}", "resume skips completed");
            Check(dialog.AcceptButton == dialog.CancelButton && dialog.CancelButton != null, "default cancel");
            Check(!controls.Any(c => c.Text.Contains(PrivateValue)), "confirmation excludes credentials");
        }
    }

    private static void WriteProfile(string parent, string id, int count)
    {
        var directory = Directory.CreateDirectory(Path.Combine(parent, id));
        var config = new ReleaseConfig { WorkDir = directory.FullName };
        // 刷新时找不到本地版本文件，必须在任何数据库请求之前退出。
        config.VersionUpdate.SearchFile = Path.Combine(directory.FullName, "frmLogin.cs");
        config.VersionUpdate.ReplacementPrefix = "PLU_V";
        for (int i = 0; i < count; i++)
        {
            config.Remote.Servers.Add(new RemoteServerConfig
            {
                Name = $"MES-{id}-{i}",
                ServiceName = "mes-server",
                Ssh = new SshConfig { Host = $"192.0.2.{i + 1}", Username = PrivateValue, Password = PrivateValue },
                Server = new ServerConfig { BuildPath = "/opt/plantumes/build" }
            });
        }
        ReleaseConfig.Save(Path.Combine(directory.FullName, "release.config"), config);
        DatabaseConfig.Save(Path.Combine(directory.FullName, "database.config"), new DatabaseConfig
        {
            Host = "192.0.2.30",
            Database = "mes_" + id,
            Username = PrivateValue,
            Password = PrivateValue
        });
    }

    private sealed class FirstPaintObserver : NativeWindow
    {
        public bool Painted { get; private set; }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x000F) Painted = true; // WM_PAINT
        }
    }

    private static void CheckForm(ReleaseProfileStore profiles, string directory)
    {
        using var form = new MainForm(directory)
        {
            ShowInTaskbar = false,
            Opacity = 0,
            WindowState = FormWindowState.Normal,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-12000, -12000)
        };
        Check(form.BackColor == ConsoleTheme.Dark.Window, "window uses its theme before first paint");
        var observer = new FirstPaintObserver();
        var list = Descendants(form).OfType<ListBox>().Single(c => c.AccessibleName == "执行日志");
        Check(list.BackColor == ConsoleTheme.Dark.Layer, "log area uses its theme before first paint");
        list.HandleCreated += (_, _) => observer.AssignHandle(list.Handle);
        var selector = Descendants(form).OfType<ConsoleButton>().Single(b => b.Style == ButtonStyle.Environment);
        var firstPaintBeforeBinding = false;
        selector.TextChanged += (_, _) => firstPaintBeforeBinding = observer.Painted;
        form.Show();
        var controls = Descendants(form).ToArray();
        Button Button(string text) => controls.OfType<Button>().Single(b => b.Text == text);
        var target = controls.OfType<TextBox>().Single(t => t.AccessibleName == "目标版本");
        var serverVersion = (Label)typeof(MainForm)
            .GetField("_serverVersion", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(form)!;
        var copyServerVersion = controls.OfType<ConsoleButton>()
            .Single(button => button.AccessibleName == "使用 MES 服务器版本作为目标版本");
        var sheet = controls.OfType<ConfigurationSheet>().Single();
        var picker = controls.OfType<ExtraFilePicker>().First();
        var deploy = Button("执行发版");
        var environment = controls.OfType<ConsoleButton>().Single(b => b.Style == ButtonStyle.Environment);

        PumpUntil(() => Button("编译打包").Enabled);
        Check(firstPaintBeforeBinding, "log list painted before initial environment binding");
        CheckMenus(form, ConsoleTheme.Dark);
        CheckSignature(form);
        var overview = controls.OfType<ListBox>().Single(c => c.AccessibleName == "执行日志").Items.Cast<LogEntry>().ToArray();
        Check(overview.Single(e => e.Kind == LogKind.Preparation).Line == "发布准备　生产环境", "preparation shows only the environment");
        Check(overview.Any(e => e.Message.Contains("刷新版本失败")), "overview keeps actionable failure");
        Check(!overview.Any(e => e.Message.Contains("frmLogin") || e.Message.Contains("release.config")), "overview omits paths");
        Check(Directory.GetFiles(profiles.ReadActive().LogDirectory, "release_*.log")
            .Any(path => File.ReadAllText(path).Contains("frmLogin.cs")), "disk keeps version file diagnostics");
        var logView = controls.OfType<ExecutionLogView>().Single();
        var rows = logView.Controls.OfType<ListBox>().Single();
        Button("刷新版本").PerformClick();
        PumpUntil(() => Button("刷新版本").Enabled);
        var refresh = rows.Items.Cast<LogEntry>().TakeLast(2).ToArray();
        Check(refresh[0].Kind == LogKind.CheckGroup && refresh[1].Progress is { Name: "本地客户端", State: ProgressState.Failed },
            "manual refresh identifies the failing item");
        Check(!refresh.Any(e => e.ToString().Contains("秒") || e.ToString().Contains("frmLogin")), "no check durations or paths");
        CheckLogGroups(logView);
        CheckOperationProgress(logView, profiles.ReadActive().LoadConfig());
        CheckBuildProgress(logView, profiles.ReadActive().LoadConfig());
        CheckReleaseProgress(logView, profiles.ReadActive().LoadConfig());
        CheckTypography(form, controls);
        Check(environment.Text == "生产环境" && environment.Detail == "PROD", "startup");
        serverVersion.Text = "1.9.9";
        typeof(MainForm).GetMethod("UpdateActions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
        target.Clear();
        copyServerVersion.PerformClick();
        Check(target.Text == "1.9.9", "copy server version to target");
        Check(!deploy.Enabled && Button("替换生成").Enabled, "existing build can generate, no unprepared deploy");
        target.Text = "1.9.10";
        var file = Path.Combine(directory, "example.dll");
        File.WriteAllText(file, "");
        picker.AddFiles([file, file]);
        Check(picker.Files.Count == 1, "duplicate file replacement");
        CheckHealthPage(form, profiles.ReadActive());
        Button("配置").PerformClick();
        CheckSignature(form);
        Check(sheet.Visible && environment.Visible, "shared selector");
        Check(Descendants(sheet).Any(c => c.Text == "mes_prd"), "current database");
        Check(!Descendants(sheet).Any(c => c.Text.Contains(PrivateValue)), "credentials excluded");
        Button("浅色模式").PerformClick();
        CheckMenus(form, ConsoleTheme.Light);
        CheckSignature(form);
        Button("发版").PerformClick();
        CheckSignature(form);
        Check(target.Text == "1.9.10" && picker.Files.Count == 1, "tabs keep user input");
        var uat = profiles.Discover().Single(w => w.ProfileId == "uat");
        void RespondToSwitch(DialogResult result)
        {
            form.BeginInvoke(() =>
            {
                var dialog = Application.OpenForms.OfType<ProfileSwitchForm>().Single();
                Check(dialog.AcceptButton == dialog.CancelButton, "switch defaults to cancel");
                Check(!Descendants(dialog).Any(c => c.Text.Contains(PrivateValue)), "switch excludes credentials");
                dialog.DialogResult = result;
            });
        }
        RespondToSwitch(DialogResult.Cancel);
        form.ActivateAsync(uat).GetAwaiter().GetResult();
        Check(target.Text == "1.9.10" && picker.Files.Count == 1 && profiles.ReadActive().ProfileId == "prd", "cancel keeps input");
        RespondToSwitch(DialogResult.OK);
        var switchTask = form.ActivateAsync(uat);
        PumpUntil(() => switchTask.IsCompleted);
        switchTask.GetAwaiter().GetResult();
        Check(environment.Text == "验收环境" && environment.Detail == "UAT", "switch");
        Check(profiles.ReadActive().ProfileId == "uat", "selection persisted");
        Check(target.Text == "" && picker.Files.Count == 0 && !deploy.Enabled, "no stale release input");
        Check(!Descendants(sheet).Any(c => c.Text.Contains("mes_prd")), "old database removed");

        var prod = profiles.Discover().Single(p => p.Type == ProfileType.PROD && p.ProfileId == "prd");
        RespondToSwitch(DialogResult.Cancel);
        form.ActivateAsync(prod).GetAwaiter().GetResult();
        Check(profiles.ReadActive().ProfileId == "uat", "production switch confirms even without changes");

        File.Delete(uat.DatabaseConfigPath);
        var reload = form.ActivateAsync();
        PumpUntil(() => reload.IsCompleted);
        reload.GetAwaiter().GetResult();
        Check(!Button("编译打包").Enabled && !Button("替换生成").Enabled && !deploy.Enabled, "reload disabled on failure");
        Check(!File.Exists(uat.DatabaseConfigPath), "no replacement database");
        Check(environment.Enabled && environment.Text == "选择环境", "recovery possible");
        form.Close();
    }

    private static void CheckSignature(MainForm form)
    {
        var signature = form.Controls.OfType<Label>().Single(c => c.Text == "Version 1.0.3 Designed By yangjun1");
        Check(signature.Visible && signature.TextAlign == ContentAlignment.MiddleRight, "shared footer is visible and right aligned");
        Check(signature.Width >= TextRenderer.MeasureText(signature.Text, signature.Font).Width, "signature fits on one line");
        Check(Math.Abs(signature.Bottom - form.ClientSize.Height) <= 2 &&
            form.ClientSize.Width - signature.Right <= form.LogicalToDeviceUnits(30), "bottom right of the window");
        Check(!form.Controls.Cast<Control>().Any(c => c != signature && c.Visible &&
            c.Bounds.IntersectsWith(signature.Bounds)), "footer does not cover page content");
    }

    private static void CheckMenus(MainForm form, ConsoleTheme theme)
    {
        using var tools = form.CreateToolsMenu();
        using var profiles = form.CreateEnvironmentMenu();
        foreach (var menu in new[] { tools, profiles })
        {
            menu.CreateControl();
            menu.Size = menu.GetPreferredSize(Size.Empty);
            menu.PerformLayout();
            using var bitmap = new Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(bitmap, menu.ClientRectangle);
            var name = menu == tools ? "tools" : "profiles";
            SavePreview(bitmap, name + (theme.IsDark ? "-dark" : "-light"));
            foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
            {
                var row = Rectangle.Intersect(item.Bounds, menu.ClientRectangle);
                int Center(int left, int right)
                {
                    var top = row.Bottom;
                    var bottom = row.Top;
                    for (var y = row.Top; y < row.Bottom; y++)
                    for (var x = left; x < right; x++)
                    {
                        var pixel = bitmap.GetPixel(x, y);
                        if (Math.Abs(pixel.GetBrightness() - theme.Surface.GetBrightness()) < 0.19) continue;
                        top = Math.Min(y, top);
                        bottom = Math.Max(y, bottom);
                    }
                    Check(bottom > top, $"{name} visible item: {item.Text} {left}..{right}");
                    return (top + bottom) / 2;
                }
                var split = row.Left + menu.LogicalToDeviceUnits(30);
                var iconCenter = Center(row.Left + menu.LogicalToDeviceUnits(5), split);
                var textCenter = Center(split, row.Right - 3);
                Check(Math.Abs(iconCenter - textCenter) <= menu.LogicalToDeviceUnits(2),
                    $"{name} aligned: {item.Text} {iconCenter}/{textCenter}");
            }
        }
    }

    private static void SavePreview(Bitmap image, string name)
    {
        var directory = Environment.GetEnvironmentVariable("CONSOLE_UI_PREVIEW");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        image.Save(Path.Combine(directory, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void CheckOperationProgress(ExecutionLogView view, ReleaseConfig config)
    {
        view.Reset();
        var rows = view.Controls.OfType<ListBox>().Single();
        var search = Descendants(view).OfType<TextBox>().Single();
        var log = new ReleaseLog(null, config);
        var servers = config.Remote.EffectiveServers();
        var group = new CheckLogGroup(log, "测试连接", "Cable", servers.Count, servers: true);
        group.Report(new(0, "数据库", "连接正常", ProgressState.Passed));
        int calls = 0;
        Task<CommandResult> Execute(RemoteServerConfig server, string command, CancellationToken token)
        {
            calls++;
            var status = group.Drain()!;
            view.RefreshStep(group.Current);
            view.Append(log.Drain());
            var last = (LogEntry)rows.Items[^1]!;
            Check(last.Label == server.DisplayName && status.Contains(server.DisplayName), "current server displayed before response");
            if (command.StartsWith("echo"))
            {
                Check(last.DisplayMessage.Contains("等待 SSH"), "SSH pending");
                return Task.FromResult(new CommandResult(0, "ok"));
            }
            Check(last.DisplayMessage.Contains("等待服务响应"), "SSH passed, service pending");
            if (calls == 8)
            {
                Check(rows.Items.Count == 6 && rows.Items.Cast<LogEntry>().First().ToString().Contains("3 台待检查"), "one row per server");
                foreach (var theme in new[] { ConsoleTheme.Light, ConsoleTheme.Dark })
                {
                    view.ApplyTheme(theme);
                    using var shot = new Bitmap(rows.Width, rows.Height);
                    rows.DrawToBitmap(shot, rows.ClientRectangle);
                    SavePreview(shot, theme.IsDark ? "checks-dark" : "checks-light");
                }
                throw new InvalidOperationException("连接超时 " + PrivateValue);
            }
            return Task.FromResult(new CommandResult(0, "active"));
        }
        try
        {
            ReleasePipeline.TestRemoteConnectionsAsync(servers, Execute, log.Detail, CancellationToken.None, group.Report)
                .GetAwaiter().GetResult();
            throw new Exception("connection should fail");
        }
        catch (InvalidOperationException ex)
        {
            group.Finish(ProgressState.Failed, ex.Message);
        }
        view.Append(log.Drain());
        var result = rows.Items.Cast<LogEntry>().ToArray();
        Check(calls == 8 && result.Length == 6 && result[0].ToString().Contains("3 台未检查"), "connection failure stops subsequent servers");
        Check(result[^1].Progress?.State == ProgressState.Failed && result[^1].ToString().Contains("连接超时"), "error replaces waiting");
        Check(result.All(e => !e.ToString().Contains("秒") && !e.ToString().Contains(PrivateValue)), "checks have no elapsed time or secrets");
        search.Text = "等待";
        Check(rows.Items.Count == 0, "stale progress not searchable");
        search.Clear();

        var services = new CheckLogGroup(log, "服务状态", "Activity", servers.Count, true);
        var pipeline = new ReleasePipeline(config, log.Detail) { ReportProgress = services.Report };
        var report = pipeline.ReadServiceStatusAsync(CancellationToken.None, (server, _, _) =>
        {
            if (server == servers[2]) throw new IOException("连接失败");
            return Task.FromResult(server == servers[1] ? new CommandResult(3, "inactive") : new CommandResult(0, "active"));
        }).GetAwaiter().GetResult();
        services.Finish(ProgressState.Passed);
        view.Append(log.Drain());
        var serviceRows = rows.Items.Cast<LogEntry>().Skip(result.Length).ToArray();
        Check(report.Active == 5 && serviceRows.Length == 8 && serviceRows[0].ToString().Contains("2 台异常"), "continue after unhealthy service");
        Check(serviceRows[2].DisplayMessage.Contains("inactive") && serviceRows[3].DisplayMessage.Contains("连接失败") &&
            serviceRows[^1].Progress?.State == ProgressState.Passed, "service results");
        var stopped = new CheckLogGroup(log, "刷新版本", "RefreshCw", 2, false);
        stopped.Report(new(1, "本地客户端", "读取版本文件"));
        stopped.Finish(ProgressState.Stopped);
        view.Append(log.Drain());
        Check(rows.Items.Cast<LogEntry>().Last().ToString().Contains("已停止"), "no waiting item after cancellation");
    }

    private static void CheckBuildProgress(ExecutionLogView view, ReleaseConfig config)
    {
        view.Reset();
        var list = view.Controls.OfType<ListBox>().Single();
        var log = new ReleaseLog(null, config);
        var pipeline = new ReleasePipeline(config, log.Detail, log.Frontend, log.Backend);
        var file = config.VersionUpdate.SearchFile;
        config.VersionUpdate.VersionRegex = @"PLU_V\d+\.\d+\.\d+";
        File.WriteAllText(file, "PLU_V1.9.9");
        var build = new BuildLogGroup(log, "编译打包", "Hammer");
        pipeline.ReportProgress = build.Report;
        LogEntry[] Entries() => list.Items.Cast<LogEntry>().ToArray();
        string? Flush()
        {
            var status = build.Drain();
            view.RefreshStep(build.Current);
            view.Append(log.Drain());
            return status;
        }

        // 模拟两个独立的构建进程，版本文件的写入和回滚使用真实实现。
        var front = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var back = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task UpdateCode(CancellationToken token)
        {
            Check(File.ReadAllText(file) == "PLU_V1.9.9", "update precedes version replacement");
            return Task.CompletedTask;
        }
        var job = pipeline.RunBuildStepsAsync("1.9.10", UpdateCode, _ => front.Task, _ => back.Task, CancellationToken.None);
        Check(File.ReadAllText(file) == "PLU_V1.9.10" && Flush() == "前端编译 · 后端打包", "both builds run after version replacement");
        var items = Entries();
        Check(items.Skip(1).Select(e => e.Line).SequenceEqual(["代码更新", "版本替换", "前端编译", "后端打包"]), "ordered build labels");
        list.SetSelected(3, true);
        back.SetResult();
        PumpUntil(() => { Flush(); return items[4].Progress?.State == ProgressState.Passed; });
        Check(!job.IsCompleted && items[3].Progress?.State == ProgressState.Running, "backend can finish first");
        front.SetResult();
        PumpUntil(() => job.IsCompleted);
        job.GetAwaiter().GetResult();
        build.Finish(ProgressState.Passed);
        Flush();
        Check(Entries().Length == 5 && ReferenceEquals(list.SelectedItem, items[3]), "stable rows and selection after reverse completion");
        Check(items[0].Step!.Status == "编译完成" && items.Skip(1).All(e => e.Progress?.State == ProgressState.Passed),
            "all build items checked");
        list.ClearSelected();
        using (var image = new Bitmap(list.Width, list.Height))
        {
            list.DrawToBitmap(image, list.ClientRectangle);
            SavePreview(image, "build-complete");
        }

        config.CodeUpdateTool = "";
        build = new BuildLogGroup(log, "编译打包", "Hammer");
        pipeline.ReportProgress = build.Report;
        var failed = pipeline.RunBuildStepsAsync("1.9.11", _ => throw new Exception("disabled updater called"),
            _ => Task.FromException(new IOException("frontend " + PrivateValue)), _ => Task.CompletedTask, CancellationToken.None);
        try
        {
            failed.GetAwaiter().GetResult();
            throw new Exception("expected compilation failure");
        }
        catch (IOException ex) { build.Finish(ProgressState.Failed, ex.Message); }
        Flush();
        var retry = Entries().Skip(5).ToArray();
        Check(retry.Length == 5 && retry[1].Progress?.State == ProgressState.Skipped, "optional update skipped");
        Check(retry[2].Progress?.State == ProgressState.Restored && File.ReadAllText(file) == "PLU_V1.9.10", "rollback on failed build");
        Check(retry[3].Progress?.State == ProgressState.Failed && retry[4].Progress?.State == ProgressState.Passed &&
            !retry[3].Line.Contains(PrivateValue), "failure stays on the correct row, without credentials or duplicate error");
        Check(items[0].Step!.Status == "编译完成", "a retry does not change the previous build");

        build = new BuildLogGroup(log, "编译打包", "Hammer");
        pipeline.ReportProgress = build.Report;
        var stopped = pipeline.RunBuildStepsAsync("1.9.10", _ => Task.CompletedTask,
            _ => Task.CompletedTask, _ => Task.FromCanceled(new CancellationToken(true)), CancellationToken.None);
        try
        {
            stopped.GetAwaiter().GetResult();
            throw new Exception("expected cancelled packaging");
        }
        catch (OperationCanceledException) { build.Finish(ProgressState.Stopped); }
        Flush();
        var cancelled = Entries().Skip(10).ToArray();
        Check(cancelled.Length == 5 && cancelled[0].Step!.Status == "已停止" &&
            cancelled[2].Progress?.State == ProgressState.Passed && cancelled[3].Progress?.State == ProgressState.Passed &&
            cancelled[4].Progress?.State == ProgressState.Stopped, "cancelling backend keeps completed steps and unchanged version");
        File.Delete(file);
    }

    private static void CheckReleaseProgress(ExecutionLogView view, ReleaseConfig config)
    {
        view.Reset();
        var rows = view.Controls.OfType<ListBox>().Single();
        var search = Descendants(view).OfType<TextBox>().Single();
        var log = new ReleaseLog(null, config);
        var servers = config.Remote.EffectiveServers();
        LogEntry[] Entries() => rows.Items.Cast<LogEntry>().ToArray();
        string? Flush(ProgressLogGroup group)
        {
            var status = group.Drain();
            view.RefreshStep(group.Current);
            view.Append(log.Drain());
            return status;
        }
        void Capture(string name)
        {
            using var image = new Bitmap(rows.Width, rows.Height);
            rows.DrawToBitmap(image, rows.ClientRectangle);
            SavePreview(image, name);
        }

        var pack = new GenerateLogGroup(log, "替换生成", "Package");
        string[] names = ["旧包备份", "文件选择", "前端处理", "后端处理"];
        for (int i = 0; i < names.Length; i++)
        {
            pack.Report(new(i + 1, names[i]));
            if (i == 1)
            {
                pack.Report(new(2, names[i], State: ProgressState.Paused));
                Check(Flush(pack) == "等待确认替换文件", "waiting for file selection");
            }
            pack.Report(new(i + 1, names[i], State: ProgressState.Passed));
        }
        pack.Finish(ProgressState.Passed);
        Flush(pack);
        Check(Entries().Skip(1).Select(r => r.Line).SequenceEqual(names), "four labels only, no file counts or paths");
        Check(Entries().Skip(1).All(e => e.Progress?.State == ProgressState.Passed), "four steps checked");
        var deploy = new DeployLogGroup(log, "执行发版", "Rocket", "生产环境", servers);
        void Verified(int i) => deploy.Report(new(i, servers[i - 1].DisplayName, "已部署 · 服务验证通过", ProgressState.Passed));
        for (int i = 1; i <= 3; i++) Verified(i);
        deploy.Report(new(4, servers[3].DisplayName, "等待服务停止"));
        Flush(deploy);
        var fourth = Entries().Last();
        Check(Entries()[6].Line == "发布范围　生产环境", "scope excludes version and package details");
        rows.SetSelected(rows.Items.Count - 1, true);
        deploy.Report(new(4, servers[3].DisplayName, "已停服 · 正在上传 JAR 4/7　mes-wipm.jar"));
        Check(Flush(deploy)!.Contains("第 4 / 7 台"), "current server and progress");
        Check(ReferenceEquals(rows.SelectedItem, fourth) && fourth.Line.Contains("mes-wipm.jar") && rows.Items.Count == 11,
            "upload stays on selected server row");
        rows.ClearSelected();
        Capture("release-upload");
        search.Text = "mes-wipm";
        Check(rows.Items.Count == 1, "current upload searchable");
        Verified(4);
        deploy.Pause(4);
        Check(Flush(deploy)!.Contains(servers[4].DisplayName) && rows.Items.Count == 0, "pause and remove stale filename");
        search.Clear();
        var next = Entries().Last();
        Check(next.Progress?.State == ProgressState.Paused && Entries()[5].Step!.Status.Contains("4 / 7"), "pause after verification");
        deploy.Report(new(5, servers[4].DisplayName, "正在停止服务"));
        Flush(deploy);
        Check(ReferenceEquals(next, Entries().Last()) && next.Progress?.State == ProgressState.Running, "resume updates next row");
        for (int i = 5; i <= 7; i++) Verified(i);
        deploy.Report(new(8, "MES 版本", "等待数据库确认"));
        Flush(deploy);
        Check(Entries()[5].Step!.Status.Contains("正在更新版本"), "not finished before database response");
        deploy.Report(new(8, "MES 版本", "PLU_V1.9.9 → PLU_V1.9.10 · 已更新", ProgressState.Passed));
        deploy.Finish(ProgressState.Passed);
        Flush(deploy);
        Check(Entries().Length == 15 && Entries()[5].Step!.Status == "发布完成 · 7 / 7 台已验证", "one row per server plus version");
        Check(Entries().All(e => !e.ToString().Contains("秒")), "no step durations");
        foreach (var theme in new[] { ConsoleTheme.Light, ConsoleTheme.Dark })
        {
            view.ApplyTheme(theme);
            Capture(theme.IsDark ? "release-dark" : "release-light");
        }

        var failed = new DeployLogGroup(log, "执行发版", "Rocket", "生产环境", servers);
        failed.Report(new(1, servers[0].DisplayName, "正在验证"));
        failed.Finish(ProgressState.Failed, $"[{servers[0].DisplayName}] 服务未正常运行 {PrivateValue}");
        Flush(failed);
        Check(Entries()[^2].Progress?.State == ProgressState.Failed && !Entries()[^2].Line.Contains(PrivateValue),
            "failure replaces running state and is redacted");
        Check(Entries()[^1].Line.Contains("6 台未发布") && Entries()[^1].Line.Contains("MES 版本未更新"), "skip remaining servers");
        Check(Entries()[5].Step!.Status.StartsWith("发布完成"), "new batch does not overwrite earlier success");
        var db = new DeployLogGroup(log, "执行发版", "Rocket", "生产环境", servers);
        for (int i = 1; i <= servers.Count; i++) db.Report(new(i, servers[i - 1].DisplayName, "已验证", ProgressState.Passed));
        db.Report(new(8, "MES 版本", "等待数据库确认"));
        db.Finish(ProgressState.Failed, "写入失败");
        Flush(db);
        Check(Entries()[^1].Line == "MES 版本　写入失败" && Entries()[^10].Step!.Status.Contains("7 / 7 台已验证 · 版本更新失败"),
            "failed version write distinct from server failure");
        var cancelled = new GenerateLogGroup(log, "替换生成", "Package");
        cancelled.Report(new(2, "文件选择", State: ProgressState.Paused));
        cancelled.Finish(ProgressState.Stopped);
        Flush(cancelled);
        Check(Entries()[^1].Progress?.State == ProgressState.Stopped && Entries()[^2].Step!.Status == "已停止", "cancel selection");
    }

    private static void CheckLogGroups(ExecutionLogView view)
    {
        var rows = view.Controls.OfType<ListBox>().Single();
        var search = Descendants(view).OfType<TextBox>().Single();
        var log = new ReleaseLog(null);
        log.Preparation("测试环境");
        log.Summary("工程文件检查通过");
        var build = log.BeginStep("编译打包", "Hammer");
        log.Summary("正在更新代码");
        log.Summary("前端编译完成");
        var generate = log.BeginStep("替换生成", "Package");
        log.Summary("已备份");
        log.Summary("服务状态");
        log.Error("服务状态检查失败");
        var deploy = log.BeginStep("执行发版", "Rocket");
        view.Reset();
        view.Append(log.Drain());
        build.Status = "编译完成";
        generate.Status = "发布包已就绪";
        deploy.Status = "已暂停";
        view.RefreshStep();
        var items = rows.Items.Cast<LogEntry>().ToArray();
        Check(items.Length == 10 && items[8].Kind == LogKind.Error, "error row");
        Check(items[2].ToString().Contains("编译完成") && items[5].ToString().Contains("发布包已就绪"), "independent step results");
        Check(rows.GetItemHeight(2) > rows.GetItemHeight(3) && rows.GetItemHeight(1) == rows.GetItemHeight(3), "only steps have extra spacing");
        search.Text = "已暂停";
        Check(rows.Items.Count == 1 && ReferenceEquals(rows.Items[0], items[^1]), "step status searchable");
        deploy.Status = "进行中";
        view.RefreshStep();
        Check(rows.Items.Count == 0, "filter follows the active step");
        search.Clear();
        rows.TopIndex = 0;
        foreach (var theme in new[] { ConsoleTheme.Light, ConsoleTheme.Dark })
        {
            view.ApplyTheme(theme);
            rows.TopIndex = 0;
            using var screenshot = new Bitmap(rows.Width, rows.Height);
            var y = rows.GetItemRectangle(2).Bottom - rows.LogicalToDeviceUnits(10);
            rows.DrawToBitmap(screenshot, rows.ClientRectangle);
            Check(screenshot.GetPixel(3, y).ToArgb() == theme.Layer.ToArgb(), "no full-width heading background");
            rows.SetSelected(2, true);
            rows.DrawToBitmap(screenshot, rows.ClientRectangle);
            Check(screenshot.GetPixel(3, y).ToArgb() == theme.Selected.ToArgb(), "selected step is highlighted");
            rows.ClearSelected();
        }
    }

    private static void CheckTypography(MainForm form, Control[] controls)
    {
        var originalSize = form.ClientSize;
        var log = controls.OfType<ExecutionLogView>().Single();
        var rows = controls.OfType<ListBox>().Single(c => c.AccessibleName == "执行日志");
        log.Reset();
        log.Append([
            new LogEntry(DateTime.Now, LogChannel.Summary, "摘要"),
            new LogEntry(DateTime.Now, LogChannel.Frontend, "前端明细"),
            new LogEntry(DateTime.Now, LogChannel.Backend, "后端明细")
        ]);
        void SelectLog(string name)
        {
            controls.OfType<Button>().Single(b => b.Text == name).PerformClick();
            CheckSignature(form);
        }
        string OnlyMessage() => rows.Items.Cast<LogEntry>().Single().Message;
        Check(OnlyMessage() == "摘要", "overview hides build details");
        SelectLog("前端编译");
        Check(OnlyMessage() == "前端明细", "frontend tab");
        var burst = Enumerable.Range(1, 96).Select(i => new LogEntry(DateTime.Now, LogChannel.Frontend, $"项目 {i}")).ToArray();
        log.Append(burst);
        Check(log.HasPendingRows && rows.Items.Count > 1 && rows.Items.Count < burst.Length, "burst spread across frames");
        PumpUntil(() => !log.HasPendingRows);
        Check(rows.Items.Cast<LogEntry>().Skip(1).SequenceEqual(burst), "all rows displayed in order");
        SelectLog("自动滚动");
        rows.TopIndex = 2;
        rows.SetSelected(3, true);
        log.Append(burst);
        Check(rows.TopIndex == 2 && rows.GetSelected(3), "reading position and selection retained");
        SelectLog("自动滚动");
        Check(rows.TopIndex > 2, "follow resumes at end");
        SelectLog("后端编译");
        Check(OnlyMessage() == "后端明细", "backend tab");
        SelectLog("总览");
        var detail = new LogEntry(DateTime.Now, LogChannel.Backend, "compile");
        log.Append(Enumerable.Repeat(detail, 31000));
        Check(OnlyMessage() == "摘要", "build output cannot evict summary");
        var line = string.Concat(Enumerable.Repeat(@"检查 D:\项目\PlantUMES\client & server  ", 15));
        log.Append([new LogEntry(DateTime.Now, LogChannel.Summary, line)]);
        var extent = rows.HorizontalExtent;
        Check(extent > rows.ClientSize.Width, "mixed Chinese and Latin log text can scroll horizontally");

        foreach (var width in new[] { 800, 1000, 1440, 1800 })
        {
            form.ClientSize = new Size(form.LogicalToDeviceUnits(width), originalSize.Height);
            CheckSignature(form);
            if (width == 800) continue; // 窄窗口隐藏副标题。
            foreach (var text in new[] { "PlantUMES", "发版控制台", "本地客户端", "服务器 MES", "目标版本" })
            {
                var label = controls.OfType<Label>().Single(c => c.Visible && c.Text == text);
                Check(label.Width >= TextRenderer.MeasureText(text, label.Font).Width, $"single line: {text} at {width}");
            }
            Check(rows.ItemHeight == form.LogicalToDeviceUnits(20), "constant log line height");
            Check(rows.Font.SizeInPoints == 9.75f && rows.HorizontalExtent == extent, "13px log text independent of window width");
        }
        form.ClientSize = originalSize;
    }

    private static void CheckLogRouting(string baseDirectory)
    {
        var logRoot = Path.Combine(baseDirectory, "log");
        var oldLog = new ReleaseLog(Path.Combine(logRoot, "prd"));
        var current = new ReleaseLog(Path.Combine(logRoot, "uat"));
        current.Preparation("new environment");
        oldLog.Backend("late event");
        Check(current.Drain().All(e => e.Message != "late event"), "late log does not enter current view");
        var oldFiles = Directory.GetFiles(Path.Combine(logRoot, "prd"), "build_backend_*.log");
        Check(oldFiles.Any(file => File.ReadAllText(file).Contains("late event")), "late output stays in old directory");
        Check(Directory.GetFiles(Path.Combine(logRoot, "uat")).All(file => !File.ReadAllText(file).Contains("late event")),
            "log directories separated");
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    private static void PumpUntil(Func<bool> complete)
    {
        var timer = Stopwatch.StartNew();
        while (!complete())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException();
            Application.DoEvents();
            Thread.Sleep(10);
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
    }
}
