using PlantUMESReleaseConsole;

namespace ConsoleUiTests;

internal static partial class Program
{
    private const string HealthJson = """
        {
          "admin": [{"name":"ADMIN-01","serviceName":"plantu-mes-admin","ssh":{"host":"192.0.2.11"}}],
          "ravencast": [
            {"name":"RV-01","serviceName":"messagequeue","ssh":{"host":"192.0.2.21"}},
            {"name":"RV-02","serviceName":"messagequeue","ssh":{"host":"192.0.2.22"}}
          ],
          "mesap":{"source":"release.config"},
          "db":{"name":"DB-01","source":"database.config","ssh":{"username":"test"}}
        }
        """;

    private static void CheckHealthRules(ReleaseWorkspace workspace)
    {
        var config = workspace.LoadConfig();
        var defaults = HealthConfig.Load(workspace, config);
        Check(defaults.UsesRelease && defaults.Targets.Count == 8, "health file optional");
        var plan = HealthConfig.Parse(HealthJson, config);
        Check(plan.Targets.Count == 11 && plan.Targets.Last().Ssh?.Host == config.Database.Host, "health groups and db host");
        Check(plan.Targets.Count(t => t.HasLicense) == 3, "only admin and rv have licenses");
        Check(HealthConfig.Parse("""{"mesap":{"servers":[]}}""", config).Targets.Count == 1, "empty explicit list");
        Check(HealthConfig.Parse("""{"mesap":{"source":"release.config","servers":[]}}""", config).Targets.Count == 8,
            "release source overrides inline list");
        const string list = """[{"name":"only","serviceName":"mes","ssh":{"host":"192.0.2.81"}}]""";
        foreach (var json in new[] { """{"mesap":""" + list + "}", """{"mesap":{"servers":""" + list + "}}" })
        {
            var inline = HealthConfig.Parse(json, config);
            Check(!inline.UsesRelease && inline.Targets.Count == 2 && inline.Targets[0].Name == "only", "inline servers");
        }
        Check(config.Remote.Servers.Count == 7, "health checks never modify release scope");
        foreach (var json in new[] { """{"mesap":{"source":"other"}}""", """{"thresholds":{"tablespaceWarningPercent":101}}""" })
        {
            try { HealthConfig.Parse(json, config); throw new Exception("invalid settings accepted"); }
            catch (InvalidDataException) { }
        }

        const string unit = "LoadState=loaded\nActiveState=active\nWorkingDirectory=/PlantUMes/Ravencast/bin";
        Check(ServiceChecks.LicensePaths(HealthGroup.RavenCast, unit).Single() ==
              "/PlantUMes/Ravencast/licenses/license.key", "rv bin directory");
        Check(ServiceChecks.LicensePaths(HealthGroup.Admin, "ExecStart={ path=/opt/admin/plantu-mes-admin ; }")
            .Single() == "/opt/admin/lic/license.lic", "admin executable path");
        Check(!ServiceChecks.ValidUnit("-a") && !ServiceChecks.ValidUnit("bad\nname"), "invalid service name");
        Check(ServiceChecks.ReadState(unit).Level == HealthLevel.Normal &&
              ServiceChecks.ReadState("").Level == HealthLevel.Unknown, "no response is not stopped");
        var license = ServiceChecks.ParseLicense("2026-12-23\n2026-12-31", "lic");
        Check(license.Days == 8 && license.Level(8) == HealthLevel.Warning && license.Level(7) == HealthLevel.Normal, "license threshold");
        Check(ServiceChecks.ParseLicense("invalid", "lic").Days == null, "bad license date");

        PartitionBoundary Boundary(string name, string upper) => new("CSRTDETDAT", name, upper, "TS", "K", true);
        var first = Boundary("P2026", "'20270101000000'");
        var next = Boundary("PART_2027", "'20280101000000'");
        Check(PartitionBoundary.Evaluate([first, next], 2027).Coverage.Level == HealthLevel.Normal, "year boundary");
        Check(PartitionBoundary.Evaluate([first with { Name = "P2027" }], 2027).Coverage.Level == HealthLevel.Error,
            "misleading partition name");
        Check(PartitionBoundary.Evaluate([first, next with { Upper = "MAXVALUE" }], 2027).Coverage.Level == HealthLevel.Unknown,
            "unbounded partition");
        var db = SampleDatabase();
        Check(db.Tablespaces[0].AutoExtend == "部分开启" && db.Tablespaces[0].Limit == 62L << 30, "mixed data files");
        Check(db.Tablespaces[0].Percent == 87.5m, "current allocation denominator");
        Check(!HealthText.Details(plan.Targets[3], null).Contains(PrivateValue), "health output excludes credentials");

        var completed = new List<HealthResult>();
        Task<HealthResult> Fake(HealthTarget node, CancellationToken token) => node.Group == HealthGroup.Admin
            ? throw new IOException(PrivateValue)
            : Task.FromResult(new HealthResult(HealthChecks.Connected, HealthChecks.Connected));
        Task.Run(() => HealthChecks.RunAsync(plan.Targets, Fake, (_, result) =>
        {
            lock (completed) completed.Add(result);
        }, CancellationToken.None)).GetAwaiter().GetResult();
        Check(completed.Count == 11 && completed.Count(r => r.State.Level == HealthLevel.Unknown) == 1,
            "failure isolated to one node");
        Check(!completed.Any(r => r.State.Text.Contains(PrivateValue)), "no raw exception");
    }

    private static DatabaseHealth SampleDatabase()
    {
        const long gb = 1L << 30;
        var db = new DatabaseHealth { TargetYear = 2027 };
        db.Tablespaces.Add(new("MESPLUS_DATA_TS", 42 * gb,
            [new("data01.dbf", 24 * gb, 38 * gb, true), new("data02.dbf", 24 * gb, 0, false)]));
        foreach (var name in new[] { "MES_INDEX", "MES_HIST", "SYSAUX", "USERS" })
            db.Tablespaces.Add(new(name, 6 * gb, [new(name + ".dbf", 10 * gb, 20 * gb, true)]));
        db.Archive.AddRange([new("归档模式", "ARCHIVELOG"), new("最近归档", "2026-12-23 09:18:52"),
            new("恢复区目录", "/u02/oracle/fra"), new("可回收", "12 GB")]);
        db.Storage.AddRange([new("恢复区 FRA", 76 * gb, 120 * gb), new("/u02", 311 * gb, 500 * gb)]);
        foreach (var table in new[] { "CSRTJUGHIS", "CSRTDETDAT", "CSRTDWGHIS", "CSRTJUGDAT", "CSRTRSTDAT", "CSRTRSTHIS" })
        {
            var missing = table == "CSRTJUGHIS";
            db.Partitions.Add(new(table, missing ? "P2026" : "P2027", missing ? "20270101000000" : "20280101000000",
                "MESPLUS_DATA_TS", "TIME_KEY", missing ? new("未覆盖", HealthLevel.Error) : new("已覆盖", HealthLevel.Normal)));
        }
        db.Maintenance.AddRange([new("存储过程", "P_ADD_YEAR_PARTITIONS · VALID"),
            new("Scheduler", "JOB_ADD_YEAR_PARTITIONS · SCHEDULED"),
            new("上次执行", "2026-12-01 02:00 · FAILED", HealthLevel.Error), new("下次执行", "2027-12-01 02:00")]);
        return db;
    }

    private static void CheckHealthPage(MainForm form, ReleaseWorkspace workspace)
    {
        var old = form.ClientSize;
        var page = Descendants(form).OfType<HealthSheet>().Single();
        var buttons = Descendants(form).OfType<Button>().ToArray();
        buttons.Single(b => b.Text == "健康检查").PerformClick();
        Check(page.Visible, "native health tab");
        File.WriteAllText(workspace.HealthConfigPath, HealthJson);
        var config = workspace.LoadConfig();
        page.Bind(workspace, config);
        var targets = page.Targets;
        Check(targets.Count == 11, "all test nodes bound");
        using var source = new CancellationTokenSource();
        page.Start(targets, source);
        foreach (var n in targets)
        {
            var expiry = n.Group == HealthGroup.Admin ? new DateOnly(2026, 12, 31) : new DateOnly(2027, 6, 30);
            var result = new HealthResult(HealthChecks.Connected,
                n.Name == "MES-prd-3" ? new("已停止", HealthLevel.Error) : new(n.Database != null ? "连接正常" : "运行中", HealthLevel.Normal),
                n.HasLicense ? new LicenseReading(expiry, new DateOnly(2026, 12, 23), "example") : null,
                n.Database != null ? SampleDatabase() : null);
            page.Report(n, result);
        }
        page.Finish();
        void CapturePage(string name, int width, int height)
        {
            form.ClientSize = new Size(form.LogicalToDeviceUnits(width), form.LogicalToDeviceUnits(height));
            form.Refresh();
            var header = buttons.Single(b => b.Text == "健康检查").Parent!;
            var headerButtons = header.Controls.OfType<Button>().Where(b => b.Visible).OrderBy(b => b.Left).ToArray();
            for (var i = 1; i < headerButtons.Length; i++)
                Check(headerButtons[i - 1].Right <= headerButtons[i].Left, "no header overlap " + width);
            if (Environment.GetEnvironmentVariable("CONSOLE_UI_PREVIEW") == null) return;
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, form.ClientRectangle with { Size = form.Size });
            SavePreview(image, "health-" + name);
        }
        var grid = Descendants(page).OfType<DataGridView>().Single(g => g.AccessibleName == "MESAP 节点");
        Check(grid.Rows.Count == 7, "all AP nodes");
        CapturePage("compact", 800, 435);
        CapturePage("main", 1366, 768);
        buttons.Single(b => b.Text.StartsWith("年度分区")).PerformClick();
        CapturePage("partitions", 1440, 850);
        var search = Descendants(page).OfType<TextBox>().Single();
        search.Text = "CSRTDETDAT";
        Check(grid.RowCount == 0 && Descendants(page).OfType<DataGridView>()
            .Single(g => g.AccessibleName == "数据库检查明细").RowCount == 1, "search partition");
        search.Clear();
        var issues = Descendants(page).OfType<CheckBox>().Single();
        issues.Checked = true;
        Check(grid.RowCount == 1, "only stopped AP");
        issues.Checked = false;
        buttons.Single(b => b.Text.StartsWith("归档")).PerformClick();
        buttons.Single(b => b.Text == "浅色模式").PerformClick();
        CapturePage("archive", 1366, 768);
        buttons.Single(b => b.Text == "深色模式").PerformClick();
        File.WriteAllText(workspace.HealthConfigPath, "{");
        page.Bind(workspace, config);
        Check(grid.RowCount == 0, "failed health reload drops old rows");
        File.Delete(workspace.HealthConfigPath);
        page.Bind(workspace, config);
        form.ClientSize = old;
    }
}
