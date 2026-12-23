using System.Diagnostics;
using PlantUMESReleaseConsole;

AssertEqual("1.0.3.0", typeof(ReleaseConfig).Assembly.GetName().Version?.ToString(), "product assembly version");
var releaseWorkflowHintMethod = typeof(MainForm).GetMethod("ReleaseWorkflowHint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
    ?? throw new InvalidOperationException("MainForm.ReleaseWorkflowHint was not found");
AssertEqual(
    "环境检查(可选) -> 测试连接(可选) -> 1 编译打包 -> 2 替换生成 -> 3 执行发版",
    Convert.ToString(releaseWorkflowHintMethod.Invoke(null, null)),
    "release workflow hint");
var releaseStepCompletionHintMethod = typeof(MainForm).GetMethod("ReleaseStepCompletionHint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
    ?? throw new InvalidOperationException("MainForm.ReleaseStepCompletionHint was not found");
AssertEqual("环境检查已完成，请执行测试连接(可选)或 1 编译打包", Convert.ToString(releaseStepCompletionHintMethod.Invoke(null, new object[] { "environment" })), "environment completion hint");
AssertEqual("测试连接已完成，请执行 1 编译打包", Convert.ToString(releaseStepCompletionHintMethod.Invoke(null, new object[] { "connection" })), "connection completion hint");
AssertEqual("1 编译打包已完成，请执行 2 替换生成", Convert.ToString(releaseStepCompletionHintMethod.Invoke(null, new object[] { "build" })), "build completion hint");
AssertEqual("2 替换生成已完成，请执行 3 执行发版", Convert.ToString(releaseStepCompletionHintMethod.Invoke(null, new object[] { "generate" })), "generate completion hint");
AssertEqual("版本发布成功，流程结束", Convert.ToString(releaseStepCompletionHintMethod.Invoke(null, new object[] { "deploy" })), "deploy completion hint");

var sample = string.Join(Environment.NewLine, new[]
{
    "[SERVICE] HOST=[mesuat] RID=[202606121340597849667] TID=[85] CHANNEL=[] TIME=[2026-06-12 13:40:59.784] CLIENT=[PC01] Type=[I] SVC=[RptJdbcService] BEGIN_END=[BEGIN] REFFUN=[tmesis.service.Service.run(288)] ",
    "PARAMETER=[{\"S-_MSGCODE\":\"SCMN-P0000\",\"S-SQL\":\"SELECT * FROM MCTMDATAMAST\"}] ",
    "\tRequest Begin",
    "",
    "[SQL] HOST=[mesuat] RID=[202606121340597849667] TID=[85] TIME=[2026-06-12 13:40:59.785] Type=[I] SVC=[RptJdbcService] DurTime=[0.00100] REFFUN=[tmesis.service.RptJdbcService.doService(74)] ",
    "select * from MCTMDATAMAST where TABLE_NAME = 'FCS_SORT_CRR_LIMIT'",
    "\t[Query Patameters]",
    "",
    "[SERVICE] HOST=[mesuat] RID=[202606121340597849667] TID=[85] CHANNEL=[] TIME=[2026-06-12 13:40:59.792] CLIENT=[PC01] Type=[I] SVC=[RptJdbcService] RESULT=[S] BEGIN_END=[END] START_TIME=[2026-06-12 13:40:59.784] DurTime=[0.008] REFFUN=[tmesis.service.Service.run(515)] ",
    "RESULT=[{\"S-_MSG\":\"S-P0000: ok\"}]",
});

var records = MesLogParser.ParseRecords(sample, "meslog-2026-06-12.2.log").ToList();
AssertEqual(3, records.Count, "record count");
AssertEqual(1, records[0].LineNumber, "first record line");
AssertEqual(5, records[1].LineNumber, "second record line");
AssertEqual("202606121340597849667", records[1].Rid, "rid from sql record");
AssertEqual("RptJdbcService", records[1].Svc, "svc from sql record");

var hits = MesLogParser.Search(sample, "meslog-2026-06-12.2.log", "FCS_SORT_CRR_LIMIT", 100).ToList();
AssertEqual(1, hits.Count, "hit count");
AssertEqual(5, hits[0].LineNumber, "continuation hit belongs to SQL header");
AssertEqual("202606121340597849667", hits[0].Rid, "hit rid");
AssertEqual("2026-06-12 13:40:59.785", hits[0].LogTime, "hit time");
AssertContains("FCS_SORT_CRR_LIMIT", hits[0].MatchedContent, "hit content");
AssertContains("select * from MCTMDATAMAST", hits[0].Context, "hit context");

var extraction = MesLogParser.ExtractRid(sample, "meslog-2026-06-12.2.log", "202606121340597849667");
AssertEqual("202606121340597849667", extraction.Rid, "extract rid");
AssertEqual(false, extraction.BoundaryIncomplete, "complete rid boundary");
AssertEqual(1, extraction.StartLine, "extract start line");
AssertEqual(9, extraction.EndLine, "extract end line");
AssertContains("BEGIN_END=[BEGIN]", extraction.Content, "begin included");
AssertContains("BEGIN_END=[END]", extraction.Content, "end included");
AssertContains("select * from MCTMDATAMAST", extraction.Content, "middle sql included");
AssertContains("\tRequest Begin" + Environment.NewLine + Environment.NewLine + "[SQL]", extraction.Content, "rid extraction keeps blank line between meslog records");

AssertEqual(hits[0].Context, LogExtractionFormatter.FormatHitsAsMesLog(new[] { hits[0] }), "hit preview keeps original meslog format");
AssertEqual(extraction.Content, LogExtractionFormatter.FormatRidResultsAsMesLog(new[] { extraction }), "rid preview keeps original meslog format");
AssertEqual(hits[0].Context + Environment.NewLine + Environment.NewLine + hits[0].Context, LogExtractionFormatter.FormatHitsAsMesLog(new[] { hits[0], hits[0] }), "multiple hit fragments keep blank line between records");
AssertNotContains("服务器:", LogExtractionFormatter.FormatHitsAsMesLog(new[] { hits[0] }), "hit output has no metadata header");
AssertNotContains("=====", LogExtractionFormatter.FormatRidResultsAsMesLog(new[] { extraction }), "rid output has no separator header");

var interleaved = string.Join(Environment.NewLine, new[]
{
    "[SERVICE] HOST=[mesuat] RID=[A] TID=[1] TIME=[2026-06-12 13:00:00.000] SVC=[SvcA] BEGIN_END=[BEGIN]",
    "A begin payload",
    "",
    "[SERVICE] HOST=[mesuat] RID=[B] TID=[2] TIME=[2026-06-12 13:00:00.001] SVC=[SvcB] BEGIN_END=[BEGIN]",
    "B payload should not be included",
    "",
    "[SERVICE] HOST=[mesuat] RID=[B] TID=[2] TIME=[2026-06-12 13:00:00.002] SVC=[SvcB] BEGIN_END=[END]",
    "",
    "[SQL] HOST=[mesuat] RID=[A] TID=[1] TIME=[2026-06-12 13:00:00.003] SVC=[SvcA]",
    "A sql payload",
    "",
    "[SERVICE] HOST=[mesuat] RID=[A] TID=[1] TIME=[2026-06-12 13:00:00.004] SVC=[SvcA] BEGIN_END=[END]",
    "A end payload",
});
var interleavedExtraction = MesLogParser.ExtractRid(interleaved, "interleaved.log", "A");
AssertEqual(false, interleavedExtraction.BoundaryIncomplete, "interleaved rid boundary");
AssertContains("A begin payload", interleavedExtraction.Content, "interleaved includes A begin");
AssertContains("A sql payload", interleavedExtraction.Content, "interleaved includes A middle");
AssertContains("A end payload", interleavedExtraction.Content, "interleaved includes A end");
AssertNotContains("B payload should not be included", interleavedExtraction.Content, "interleaved excludes other rid");

var rolledMarkedOutput = string.Join(Environment.NewLine, new[]
{
    "__LOG_FILE__=./meslog-2026-06-12.2.log",
    "__LOG_LINE__=900",
    "[SERVICE] HOST=[mesuat] RID=[ROLL] TID=[1] TIME=[2026-06-12 23:59:59.900] SVC=[SvcA] BEGIN_END=[BEGIN]",
    "roll begin payload",
    "__END_LOG_RECORD__",
    "__LOG_FILE__=./meslog.log",
    "__LOG_LINE__=1",
    "[SERVICE] HOST=[mesuat] RID=[ROLL] TID=[1] TIME=[2026-06-13 00:00:00.001] SVC=[SvcA] BEGIN_END=[END]",
    "roll end payload",
    "__END_LOG_RECORD__",
});
var rolledExtraction = MesLogParser.ExtractRidFromRecords(MesLogParser.ParseMarkedRecords(rolledMarkedOutput), "mes", "ROLL");
AssertEqual(false, rolledExtraction.BoundaryIncomplete, "rolled file rid boundary");
AssertEqual(900, rolledExtraction.StartLine, "rolled file start line");
AssertEqual(1, rolledExtraction.EndLine, "rolled file end line");
AssertContains("roll begin payload" + Environment.NewLine + Environment.NewLine + "[SERVICE]", rolledExtraction.Content, "rolled file keeps command order");

var realLogPath = @"C:\Users\SEMI\Desktop\fsdownload\meslog-2026-06-12.2.log";
if (File.Exists(realLogPath))
{
    var realExtraction = MesLogParser.ExtractRid(File.ReadAllText(realLogPath), realLogPath, "202606121340597849667");
    AssertEqual(false, realExtraction.BoundaryIncomplete, "real log rid boundary");
    AssertEqual(5, realExtraction.StartLine, "real log rid start line");
    AssertEqual(44, realExtraction.EndLine, "real log rid end line");
    AssertContains("BEGIN_END=[BEGIN]", realExtraction.Content, "real log includes begin");
    AssertContains("BEGIN_END=[END]", realExtraction.Content, "real log includes end");
    AssertContains("tmesis.service.AbstractMesService.submitDbConnection", realExtraction.Content, "real log includes late same-rid record");
}

var special = LogExtractionCommandBuilder.ShellSingleQuote("SCMN-P0000 | rm -rf / '$x'");
AssertEqual("'SCMN-P0000 | rm -rf / '\\''$x'\\'''", special, "shell single quote");

var defaultLogConfig = new LogExtractionConfig();
defaultLogConfig.ApplyDefaults();
AssertEqual(3, defaultLogConfig.DefaultHours, "default log search range hours");
var futurePointRequest = new LogTimeRangeRequest(Array.Empty<RemoteServerConfig>(), DateTime.Now.AddMinutes(5), TimeSpan.FromMinutes(10));
AssertEqual(true, futurePointRequest.EndTime <= DateTime.Now.AddSeconds(1), "time point request clamps end time to now");
AssertEqual(futurePointRequest.TimePoint.AddMinutes(-10).ToString("yyyy-MM-dd HH:mm"), futurePointRequest.StartTime.ToString("yyyy-MM-dd HH:mm"), "time point request calculates start from before range");
AssertEqual(true, LocalLogExtractionService.IsLogFileNameRelevantForRange("meslog-2026-06-26.3.log", DateTime.Parse("2026-06-26 09:43:00"), DateTime.Parse("2026-06-26 09:54:00")), "dated meslog file matches same day range");
AssertEqual(false, LocalLogExtractionService.IsLogFileNameRelevantForRange("meslog-2026-06-25.17.log", DateTime.Parse("2026-06-26 09:43:00"), DateTime.Parse("2026-06-26 09:54:00")), "dated meslog file outside range is skipped before probing");
AssertEqual(false, LocalLogExtractionService.IsLogFileNameRelevantForRange("meslog-1.log", DateTime.Parse("2026-06-26 09:43:00"), DateTime.Parse("2026-06-26 09:54:00")), "non-dated meslog rollover is skipped before probing");
AssertEqual(true, LocalLogExtractionService.IsLogFileNameRelevantForRange("meslog.log", DateTime.Today.AddHours(9), DateTime.Today.AddHours(10)), "current meslog is kept for today's range");
AssertEqual(false, LocalLogExtractionService.IsLogFileNameRelevantForRange("meslog.log", DateTime.Today.AddDays(-1).AddHours(9), DateTime.Today.AddDays(-1).AddHours(10)), "current meslog is skipped for historical range");
var overLimitLogConfig = new LogExtractionConfig { MaxResultsPerServer = 999, DefaultHours = 99 };
overLimitLogConfig.ApplyDefaults();
AssertEqual(100, overLimitLogConfig.MaxResultsPerServer, "log max results cap");
AssertEqual(24, overLimitLogConfig.DefaultHours, "log default hours cap");

var commandConfig = new LogExtractionConfig();
var today = DateTime.Today;
var todayText = today.ToString("yyyy-MM-dd");
var command = LogExtractionCommandBuilder.BuildSearchCommand(
    commandConfig,
    new ServerConfig { BuildPath = "/PlantUMes/MesServer" },
    "SCMN-P0000",
    today.AddHours(12),
    today.AddHours(13),
    100);
AssertContains("cd '/PlantUMes/MesServer/log' && find .", command, "search command changes to log dir");
AssertContains("-name 'meslog.log' -o -name 'meslog-" + todayText + ".log' -o -name 'meslog-" + todayText + ".*.log'", command, "search command today file patterns");
AssertNotContains("-name 'meslog-*.log'", command, "search command should not scan all rolled logs for default patterns");
AssertContains("-v from='" + today.AddHours(12).ToString("yyyy-MM-dd HH:mm:ss") + "' -v to='" + today.AddHours(13).ToString("yyyy-MM-dd HH:mm:ss") + "'", command, "search command log time range");
AssertContains("-newermt '" + today.AddHours(12).ToString("yyyy-MM-dd HH:mm:ss") + "'", command, "search command uses start-time mtime prefilter");
AssertNotContains("grep -Z", command, "search command should not double-scan with grep before awk");
AssertContains("sort -zV | xargs -0 -r awk", command, "search command sorts files before single awk scan");
AssertContains("nice -n 19", command, "search command lowers cpu priority");
AssertContains("ionice -c2 -n7", command, "search command lowers io priority");
AssertContains("timeout 60s", command, "search command has remote timeout");
AssertContains("flock", command, "search command queues remote scans");
AssertNotContains("tolower(block)", command, "search command should not lowercase whole log blocks");
AssertNotContains("block=$0", command, "search command should not build whole log blocks");
AssertContains("tolower($0)", command, "search command should match line by line");
AssertContains("nextfile", command, "search command should stop scanning files after end time");

var historicalStart = today.AddDays(-2).AddHours(1);
var historicalEnd = today.AddDays(-2).AddHours(2);
var historicalDayText = today.AddDays(-2).ToString("yyyy-MM-dd");
var historicalCommand = LogExtractionCommandBuilder.BuildSearchCommand(
    commandConfig,
    new ServerConfig { BuildPath = "/PlantUMes/MesServer" },
    "SCMN-P0000",
    historicalStart,
    historicalEnd,
    100);
AssertContains("-name 'meslog-" + historicalDayText + ".log' -o -name 'meslog-" + historicalDayText + ".*.log'", historicalCommand, "historical command includes target date");
AssertNotContains("-name 'meslog.log'", historicalCommand, "historical command should not scan current meslog");

var multiDayStart = today.AddDays(-2).AddHours(23);
var multiDayEnd = today.AddDays(-1).AddHours(1);
var multiDayStartText = today.AddDays(-2).ToString("yyyy-MM-dd");
var multiDayEndText = today.AddDays(-1).ToString("yyyy-MM-dd");
var multiDayCommand = LogExtractionCommandBuilder.BuildSearchCommand(
    commandConfig,
    new ServerConfig { BuildPath = "/PlantUMes/MesServer" },
    "SCMN-P0000",
    multiDayStart,
    multiDayEnd,
    100);
AssertContains("-name 'meslog-" + multiDayStartText + ".*.log'", multiDayCommand, "multi-day command includes start date");
AssertContains("-name 'meslog-" + multiDayEndText + ".*.log'", multiDayCommand, "multi-day command includes end date");
AssertNotContains("-name 'meslog.log'", multiDayCommand, "historical multi-day command should not scan current meslog");

var ridCommand = LogExtractionCommandBuilder.BuildRidCommand(
    commandConfig,
    new ServerConfig { BuildPath = "/PlantUMes/MesServer" },
    "202606121340597849667",
    DateTime.Parse("2026-06-12 12:59:00"),
    DateTime.Parse("2026-06-12 13:01:00"),
    100);
AssertContains("| sort -zV |", ridCommand, "rid command uses version sort");

var savedConfigPath = Path.Combine(Path.GetTempPath(), "PlantUMESReleaseConsole-test-" + Guid.NewGuid().ToString("N"), "release.config");
ReleaseConfig.Save(savedConfigPath, new ReleaseConfig());
var savedConfigText = File.ReadAllText(savedConfigPath);
AssertNotContains("logExtraction", savedConfigText, "release config save should not write log extraction settings");
AssertNotContains("LogExtraction", savedConfigText, "release config save should not write log extraction property");
AssertNotContains("codeUpdateExecutable", savedConfigText, "release config save should not write code update executable");
AssertContains("\"secondPwdCheck\": false", savedConfigText, "release config save writes boolean second password check");

var configRoot = Path.Combine(Path.GetTempPath(), "PlantUMESReleaseConsole-config-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(configRoot);
var releaseConfigPath = Path.Combine(configRoot, "release.config");
File.WriteAllText(releaseConfigPath, """
{
  "workDir": "D:/base-work",
  "codeUpdateTool": "svn",
  "remote": {
    "updateFileName": "PlantUMesClient.ZIP",
    "servers": [
      {
        "name": "mes-1",
        "serviceName": "svc-base",
        "ssh": { "host": "base-host", "port": 22, "username": "base-user", "password": "base-pass" },
        "server": { "buildPath": "/data/base" }
      }
    ]
  }
}
""");
File.WriteAllText(Path.Combine(configRoot, "release.local.config"), """
{
  "remote": {
    "servers": [
      {
        "name": "mes-1",
        "serviceName": "svc-local",
        "ssh": { "host": "local-host", "port": 22, "username": "local-user", "password": "local-pass", "secondPwdCheck": true },
        "server": { "buildPath": "/data/local" }
      }
    ]
  }
}
""");
var mergedConfig = ReleaseConfig.LoadOrCreate(releaseConfigPath);
AssertEqual("D:/base-work", mergedConfig.WorkDir, "base workdir preserved");
AssertEqual("svc-local", mergedConfig.Remote.EffectiveServers()[0].ServiceName, "local override service name");
AssertEqual("local-user", mergedConfig.Remote.EffectiveServers()[0].Ssh.Username, "local override username");
AssertEqual(true, mergedConfig.Remote.EffectiveServers()[0].Ssh.SecondPwdCheck, "local override second password check");
AssertEqual("/data/local", mergedConfig.Remote.EffectiveServers()[0].Server.BuildPath, "local override build path");

var databaseConfigRoot = Path.Combine(Path.GetTempPath(), "PlantUMESReleaseConsole-database-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(databaseConfigRoot);
var unifiedDatabasePath = Path.Combine(databaseConfigRoot, "database.config");
File.WriteAllText(unifiedDatabasePath, """
{
  "provider": "vastbase",
  "host": "vastbase-host",
  "port": 5432,
  "database": "mesdb",
  "programName": "MESClient",
  "username": "mes-user",
  "password": "mes-pass"
}
""");
var unifiedDatabaseConfig = DatabaseConfig.LoadOrCreate(unifiedDatabasePath);
AssertEqual("vastbase", GetStringProperty(unifiedDatabaseConfig, "Provider"), "unified database provider");
AssertEqual("vastbase-host", GetStringProperty(unifiedDatabaseConfig, "Host"), "unified database host");
AssertEqual(5432, GetIntProperty(unifiedDatabaseConfig, "Port"), "unified database port");
AssertEqual("mesdb", GetStringProperty(unifiedDatabaseConfig, "Database"), "unified database name");
AssertEqual("mes-user", GetStringProperty(unifiedDatabaseConfig, "Username"), "unified database username");
AssertEqual("mes-pass", GetStringProperty(unifiedDatabaseConfig, "Password"), "unified database password");
AssertEqual("MESClient", unifiedDatabaseConfig.ProgramName, "database program name");
AssertEqual(false, HasProperty(new VersionUpdateConfig(), "ProgramName"), "version update has no programName field");
AssertEqual(false, HasProperty(unifiedDatabaseConfig, "Schema"), "unified database has no schema field");
AssertEqual(false, HasProperty(unifiedDatabaseConfig, "ConnectTimeoutSeconds"), "unified database has no connection timeout field");
AssertEqual(false, HasProperty(unifiedDatabaseConfig, "Options"), "unified database has no options field");
var savedUnifiedDatabasePath = Path.Combine(databaseConfigRoot, "database.saved.config");
DatabaseConfig.Save(savedUnifiedDatabasePath, unifiedDatabaseConfig);
using (var savedUnifiedDatabase = System.Text.Json.JsonDocument.Parse(File.ReadAllText(savedUnifiedDatabasePath)))
{
    var savedFieldNames = string.Join(",", savedUnifiedDatabase.RootElement.EnumerateObject().Select(property => property.Name));
    AssertEqual("provider,host,port,database,programName,username,password", savedFieldNames, "saved unified database fields");
}

var legacyDatabaseRoot = Path.Combine(Path.GetTempPath(), "PlantUMESReleaseConsole-legacy-database-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(legacyDatabaseRoot);
var legacyReleaseConfigPath = Path.Combine(legacyDatabaseRoot, "release-config.json");
File.WriteAllText(legacyReleaseConfigPath, """
{
  "versionUpdate": {}
}
""");
File.WriteAllText(Path.Combine(legacyDatabaseRoot, "database.config"), """
{
  "oracleUrl": "//192.168.177.15:1521/MESUATPDB",
  "username": "legacy-user",
  "password": "legacy-pass",
  "programName": "LegacyClient"
}
""");
var legacyReleaseConfig = ReleaseConfig.LoadOrCreate(legacyReleaseConfigPath);
AssertEqual("oracle", legacyReleaseConfig.Database.Provider, "legacy database provider");
AssertEqual("192.168.177.15", legacyReleaseConfig.Database.Host, "legacy database host");
AssertEqual(1521, legacyReleaseConfig.Database.Port, "legacy database port");
AssertEqual("MESUATPDB", legacyReleaseConfig.Database.Database, "legacy database service");
AssertEqual("legacy-user", legacyReleaseConfig.Database.Username, "legacy database username");
AssertEqual("legacy-pass", legacyReleaseConfig.Database.Password, "legacy database password");
AssertEqual("LegacyClient", legacyReleaseConfig.Database.ProgramName, "legacy program name migration");
AssertEqual(":programName", DatabaseConnectionFactory.ParameterMarker(new DatabaseConfig { Provider = "oracle" }, "programName"), "oracle parameter marker");
AssertEqual("@programName", DatabaseConnectionFactory.ParameterMarker(new DatabaseConfig { Provider = "mysql" }, "programName"), "mysql parameter marker");
AssertEqual("@programName", DatabaseConnectionFactory.ParameterMarker(new DatabaseConfig { Provider = "sqlserver" }, "programName"), "sqlserver parameter marker");
AssertEqual("@programName", DatabaseConnectionFactory.ParameterMarker(new DatabaseConfig { Provider = "vastbase" }, "programName"), "vastbase parameter marker");
using (var oracleConnection = DatabaseConnectionFactory.Create(new DatabaseConfig { Provider = "oracle", Host = "db-host", Port = 1521, Database = "mes", Username = "u", Password = "p" }))
using (var mysqlConnection = DatabaseConnectionFactory.Create(new DatabaseConfig { Provider = "mysql", Host = "db-host", Port = 3306, Database = "mes", Username = "u", Password = "p" }))
using (var sqlServerConnection = DatabaseConnectionFactory.Create(new DatabaseConfig { Provider = "sqlserver", Host = "db-host", Port = 1433, Database = "mes", Username = "u", Password = "p" }))
using (var vastbaseConnection = DatabaseConnectionFactory.Create(new DatabaseConfig { Provider = "vastbase", Host = "db-host", Port = 5432, Database = "mes", Username = "u", Password = "p" }))
{
    AssertEqual("OracleConnection", oracleConnection.GetType().Name, "oracle connection type");
    AssertEqual("MySqlConnection", mysqlConnection.GetType().Name, "mysql connection type");
    AssertEqual("SqlConnection", sqlServerConnection.GetType().Name, "sqlserver connection type");
    AssertEqual("NpgsqlConnection", vastbaseConnection.GetType().Name, "vastbase connection type");
    AssertEqual(false, new Oracle.ManagedDataAccess.Client.OracleConnectionStringBuilder(oracleConnection.ConnectionString).Pooling, "oracle connection pooling disabled");
    AssertEqual(false, new MySqlConnector.MySqlConnectionStringBuilder(mysqlConnection.ConnectionString).Pooling, "mysql connection pooling disabled");
    AssertEqual(false, new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(sqlServerConnection.ConnectionString).Pooling, "sqlserver connection pooling disabled");
    AssertEqual(false, new Npgsql.NpgsqlConnectionStringBuilder(vastbaseConnection.ConnectionString).Pooling, "vastbase connection pooling disabled");
}

var pathToolConfig = new ReleaseConfig
{
    WorkDir = Environment.CurrentDirectory,
    CodeUpdateTool = "git",
    Remote = new RemoteConfig
    {
        Servers =
        {
            new RemoteServerConfig { Name = "ok", ServiceName = "mes", Ssh = new SshConfig { Host = "ok", Username = "u", Password = "p" }, Server = new ServerConfig { BuildPath = "/PlantUMes/MesServer" } },
        }
    }
};
AssertNotContains("codeUpdateExecutable", pathToolConfig.ValidateForDeploy(), "git/svn from PATH should not require executable config");

var cancelHookCalled = false;
var remoteStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
using var unblockRemote = new ManualResetEventSlim(false);
using var cancelCts = new CancellationTokenSource();
var cancelableRemoteTask = CancelableRemoteOperation.RunAsync(
    () =>
    {
        remoteStarted.SetResult(true);
        unblockRemote.Wait(TimeSpan.FromSeconds(5));
        return new CommandResult(0, "unexpected");
    },
    () =>
    {
        cancelHookCalled = true;
        unblockRemote.Set();
    },
    cancelCts.Token);
await remoteStarted.Task;
cancelCts.Cancel();
await AssertThrowsAsync<OperationCanceledException>(() => cancelableRemoteTask, "cancelable remote operation");
AssertEqual(true, cancelHookCalled, "cancel hook invoked");

var sharedClientFactoryCalls = 0;
TestDisposableClient? finalSharedClient = null;
using (var sharedClient = new ReusableRemoteClient<TestDisposableClient>(() =>
       {
           sharedClientFactoryCalls++;
           return new TestDisposableClient();
       }))
{
    var firstClient = sharedClient.GetOrCreate();
    var secondClient = sharedClient.GetOrCreate();
    AssertEqual(true, ReferenceEquals(firstClient, secondClient), "scp downloads reuse one client");
    AssertEqual(1, sharedClientFactoryCalls, "scp shared client created once");

    sharedClient.Reset();
    AssertEqual(true, firstClient.IsDisposed, "scp reset disposes the previous client");
    var reconnectedClient = sharedClient.GetOrCreate();
    finalSharedClient = reconnectedClient;
    AssertEqual(false, ReferenceEquals(firstClient, reconnectedClient), "scp creates a new client after reset");
    AssertEqual(2, sharedClientFactoryCalls, "scp shared client recreated after reset");
}
AssertEqual(true, finalSharedClient!.IsDisposed, "scp using scope disposes the shared client");

var config = new ReleaseConfig
{
    WorkDir = Environment.CurrentDirectory,
    Remote = new RemoteConfig
    {
        Servers =
        {
            new RemoteServerConfig { Name = "ok", ServiceName = "mes", Ssh = new SshConfig { Host = "ok", Username = "u", Password = "p" }, Server = new ServerConfig { BuildPath = "/PlantUMes/MesServer" } },
            new RemoteServerConfig { Name = "bad", ServiceName = "mes", Ssh = new SshConfig { Host = "bad", Username = "u", Password = "p" }, Server = new ServerConfig { BuildPath = "/PlantUMes/MesServer" } },
        }
    }
};
var markedOutput = string.Join(Environment.NewLine, new[]
{
    "__LOG_FILE__=./meslog.log",
    "__LOG_LINE__=5",
    "[SERVICE] HOST=[mesuat] RID=[R1] TID=[1] TIME=[2026-06-12 13:00:00.000] SVC=[SvcA] BEGIN_END=[BEGIN]",
    "ERR-CODE-1",
    "__END_LOG_RECORD__",
    "__LOG_FILE__=./meslog.log",
    "__LOG_LINE__=9",
    "[SERVICE] HOST=[mesuat] RID=[R2] TID=[2] TIME=[2026-06-12 13:00:01.000] SVC=[SvcB] BEGIN_END=[BEGIN]",
    "ERR-CODE-1",
    "__END_LOG_RECORD__",
});
var service = new LogExtractionService(config, (server, command, token) =>
{
    if (server.DisplayName == "bad") throw new InvalidOperationException("ssh failed");
    return Task.FromResult(new CommandResult(0, markedOutput));
}, _ => { });
var serviceResult = await service.SearchAsync(
    new LogSearchRequest(config.Remote.EffectiveServers(), "ERR-CODE-1", DateTime.Parse("2026-06-12 12:59:00"), DateTime.Parse("2026-06-12 13:01:00"), 1),
    CancellationToken.None);
AssertEqual(1, serviceResult.Hits.Count, "service max results per server");
AssertEqual("ok", serviceResult.Hits[0].ServerName, "service hit server");
AssertEqual(1, serviceResult.Failures.Count, "service failure count");
AssertEqual("bad", serviceResult.Failures[0].ServerName, "service failure server");
AssertThrows<ArgumentOutOfRangeException>(
    () => new LogSearchRequest(config.Remote.EffectiveServers(), "ERR-CODE-1", DateTime.Parse("2026-06-12 12:00:00"), DateTime.Parse("2026-06-13 12:00:01"), 100),
    "search request rejects ranges over 24 hours");
AssertThrows<ArgumentOutOfRangeException>(
    () => new LogSearchRequest(config.Remote.EffectiveServers(), "ERR-CODE-1", DateTime.Parse("2026-06-12 12:00:00"), DateTime.Parse("2026-06-12 13:00:00"), 101),
    "search request rejects max results over 100");

var lineHitOutput = string.Join(Environment.NewLine, new[]
{
    "__LOG_FILE__=./meslog.log",
    "__LOG_LINE__=6",
    "[SQL] HOST=[mesuat] RID=[LINE-RID] TID=[1] TIME=[2026-06-12 13:00:00.001] SVC=[LineSvc]",
    "select * from WIPMLOTTMAST where LOT_ID = ?",
    "__END_LOG_RECORD__",
});
var lineHitService = new LogExtractionService(config, (server, command, token) => Task.FromResult(new CommandResult(0, lineHitOutput)), _ => { });
var lineHitResult = await lineHitService.SearchAsync(
    new LogSearchRequest(config.Remote.EffectiveServers().Take(1).ToList(), "WIPMLOTTMAST", DateTime.Parse("2026-06-12 12:59:00"), DateTime.Parse("2026-06-12 13:01:00"), 100),
    CancellationToken.None);
AssertEqual(1, lineHitResult.Hits.Count, "line hit count");
AssertEqual(6, lineHitResult.Hits[0].LineNumber, "line hit keeps matched line number");
AssertEqual("LINE-RID", lineHitResult.Hits[0].Rid, "line hit keeps rid from current header");
AssertEqual("LineSvc", lineHitResult.Hits[0].Svc, "line hit keeps svc from current header");
AssertEqual("2026-06-12 13:00:00.001", lineHitResult.Hits[0].LogTime, "line hit keeps time from current header");
AssertEqual("select * from WIPMLOTTMAST where LOT_ID = ?", lineHitResult.Hits[0].MatchedContent, "line hit matched content");
AssertContains("[SQL] HOST=[mesuat] RID=[LINE-RID]", lineHitResult.Hits[0].Context, "line hit context includes header for preview");

var concurrencyConfig = new ReleaseConfig
{
    WorkDir = Environment.CurrentDirectory,
    Remote = new RemoteConfig
    {
        Servers =
        {
            TestServer("s1"),
            TestServer("s2"),
        }
    }
};
var activeSearches = 0;
var maxActiveSearches = 0;
var startedSearches = 0;
var bothSearchesStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var concurrentService = new LogExtractionService(concurrencyConfig, async (server, command, token) =>
{
    var active = Interlocked.Increment(ref activeSearches);
    UpdateMax(ref maxActiveSearches, active);
    if (Interlocked.Increment(ref startedSearches) == 2) bothSearchesStarted.TrySetResult(true);
    await Task.WhenAny(bothSearchesStarted.Task, Task.Delay(300, token));
    Interlocked.Decrement(ref activeSearches);
    return new CommandResult(0, MarkedRecord(server.DisplayName + "-RID", server.DisplayName + "-KEY"));
}, _ => { });
var concurrentResult = await concurrentService.SearchAsync(
    new LogSearchRequest(concurrencyConfig.Remote.EffectiveServers(), "KEY", DateTime.Parse("2026-06-12 12:59:00"), DateTime.Parse("2026-06-12 13:01:00"), 100),
    CancellationToken.None);
AssertEqual(2, concurrentResult.Hits.Count, "concurrent search returns all hits");
AssertEqual(2, maxActiveSearches, "searches overlap across servers");

var partialFailureConfig = new ReleaseConfig
{
    WorkDir = Environment.CurrentDirectory,
    Remote = new RemoteConfig
    {
        Servers =
        {
            TestServer("bad"),
            TestServer("good"),
        }
    }
};
var partialService = new LogExtractionService(partialFailureConfig, async (server, command, token) =>
{
    await Task.Delay(50, token);
    if (server.DisplayName == "bad") throw new InvalidOperationException("ssh failed");
    return new CommandResult(0, MarkedRecord("GOOD-RID", "ERR-CODE-2"));
}, _ => { });
var partialResult = await partialService.SearchAsync(
    new LogSearchRequest(partialFailureConfig.Remote.EffectiveServers(), "ERR-CODE-2", DateTime.Parse("2026-06-12 12:59:00"), DateTime.Parse("2026-06-12 13:01:00"), 100),
    CancellationToken.None);
AssertEqual(1, partialResult.Hits.Count, "concurrent partial failure keeps successful hits");
AssertEqual("good", partialResult.Hits[0].ServerName, "partial failure hit server");
AssertEqual(1, partialResult.Failures.Count, "concurrent partial failure count");
AssertEqual("bad", partialResult.Failures[0].ServerName, "concurrent partial failure server");

var batchRidCommand = LogExtractionCommandBuilder.BuildRidCommand(
    commandConfig,
    new ServerConfig { BuildPath = "/PlantUMes/MesServer" },
    new[] { "RID-A", "RID B|'$x" },
    DateTime.Parse("2026-06-12 12:59:00"),
    DateTime.Parse("2026-06-12 13:01:00"),
    100);
AssertContains("-v rids=", batchRidCommand, "batch rid command passes rid list");
AssertContains("RID-A", batchRidCommand, "batch rid command contains first rid");
AssertContains("RID B|'\\''$x", batchRidCommand, "batch rid command shell-quotes single quote in rid");
AssertContains("| sort -zV |", batchRidCommand, "batch rid command keeps version sort");
AssertContains("find . -maxdepth 1", batchRidCommand, "batch rid command keeps shallow find");
AssertContains("nice -n 19", batchRidCommand, "batch rid command lowers cpu priority");
AssertContains("ionice -c2 -n7", batchRidCommand, "batch rid command lowers io priority");
AssertContains("timeout 60s", batchRidCommand, "batch rid command has remote timeout");

var ridWindowCommand = LogExtractionCommandBuilder.BuildRidCommand(
    commandConfig,
    new ServerConfig { BuildPath = "/PlantUMes/MesServer" },
    new[] { "202606121423591049128" },
    DateTime.Parse("2026-06-12 00:00:00"),
    DateTime.Parse("2026-06-12 23:59:59"),
    100);
AssertContains("-name 'meslog-2026-06-12.log' -o -name 'meslog-2026-06-12.*.log'", ridWindowCommand, "rid command uses rid date file patterns");
AssertContains("-v from='2026-06-12 14:18:59' -v to='2026-06-12 14:53:59'", ridWindowCommand, "rid command narrows time range from rid timestamp");

var batchConfig = new ReleaseConfig
{
    WorkDir = Environment.CurrentDirectory,
    Remote = new RemoteConfig
    {
        Servers =
        {
            TestServer("batch"),
        }
    }
};
var batchCommandCount = 0;
var batchService = new LogExtractionService(batchConfig, (server, command, token) =>
{
    batchCommandCount++;
    AssertContains("RID-A", command, "batch extract command includes RID-A");
    AssertContains("RID-B", command, "batch extract command includes RID-B");
    return Task.FromResult(new CommandResult(0, string.Join(Environment.NewLine, new[]
    {
        MarkedRecord("RID-A", "A begin", beginEnd: "BEGIN"),
        MarkedRecord("RID-A", "A end", beginEnd: "END"),
        MarkedRecord("RID-B", "B begin", beginEnd: "BEGIN"),
        MarkedRecord("RID-B", "B end", beginEnd: "END"),
    })));
}, _ => { });
var batch = await batchService.ExtractRidAsync(new[]
{
    new LogSearchHit("batch", "./meslog.log", 1, "2026-06-12 13:00:00.000", "RID-A", "SvcA", "A", "A"),
    new LogSearchHit("batch", "./meslog.log", 2, "2026-06-12 13:00:01.000", "RID-B", "SvcB", "B", "B"),
}, DateTime.Parse("2026-06-12 12:59:00"), DateTime.Parse("2026-06-12 13:01:00"), CancellationToken.None);
AssertEqual(1, batchCommandCount, "batch rid extraction scans each server once");
AssertEqual(2, batch.Results.Count, "batch rid extraction returns each rid");
AssertEqual(false, batch.Results.Single(result => result.Rid == "RID-A").BoundaryIncomplete, "batch RID-A complete boundary");
AssertEqual(false, batch.Results.Single(result => result.Rid == "RID-B").BoundaryIncomplete, "batch RID-B complete boundary");

var telemetryLogs = new List<string>();
var telemetryService = new LogExtractionService(concurrencyConfig, (server, command, token) =>
    Task.FromResult(new CommandResult(0, MarkedRecord(server.DisplayName + "-RID", "TRACE-KEY"))),
    telemetryLogs.Add);
var telemetryResult = await telemetryService.SearchAsync(
    new LogSearchRequest(concurrencyConfig.Remote.EffectiveServers(), "TRACE-KEY", DateTime.Parse("2026-06-12 12:59:00"), DateTime.Parse("2026-06-12 13:01:00"), 100),
    CancellationToken.None);
AssertEqual(2, telemetryResult.Hits.Count, "telemetry search hits");
AssertContains("日志检索总耗时", string.Join(Environment.NewLine, telemetryLogs), "telemetry logs total search elapsed");
AssertContains("总命中 2 条", string.Join(Environment.NewLine, telemetryLogs), "telemetry logs hit count");
AssertContains("失败 0 台", string.Join(Environment.NewLine, telemetryLogs), "telemetry logs failure count");

var gate = new UiOperationGate();
AssertEqual(true, gate.TryEnter(), "ui gate first enter");
AssertEqual(false, gate.TryEnter(), "ui gate blocks reentry");
gate.Exit();
AssertEqual(true, gate.TryEnter(), "ui gate reopens after exit");
gate.Exit();

var defaultRemoteConfig = new RemoteConfig();
AssertEqual(30, defaultRemoteConfig.ConnectTimeoutSeconds, "remote default connect timeout");
AssertEqual(300, defaultRemoteConfig.OperationTimeoutSeconds, "remote default operation timeout");
AssertEqual(false, new SshConfig().SecondPwdCheck, "second password check disabled by default");

var directServiceServer = TestServer("direct-service", "plantu-mes");
var checkedServiceServer = TestServer("checked-service", "plantu-mes");
checkedServiceServer.Ssh.SecondPwdCheck = true;
AssertEqual(false, InvokePrivateStatic<bool>("ShouldUseSecondPasswordCheck", directServiceServer, "stop"), "direct server keeps original stop command path");
AssertEqual(true, InvokePrivateStatic<bool>("ShouldUseSecondPasswordCheck", checkedServiceServer, "stop"), "checked server uses interactive stop command path");
AssertEqual(true, InvokePrivateStatic<bool>("ShouldUseSecondPasswordCheck", checkedServiceServer, "start"), "checked server uses interactive start command path");
AssertEqual(false, InvokePrivateStatic<bool>("ShouldUseSecondPasswordCheck", checkedServiceServer, "is-active"), "checked server keeps original status command path");
AssertEqual(false, InvokePrivateStatic<bool>("ShouldUseSecondPasswordCheck", checkedServiceServer, "status"), "checked server keeps original service detail path");
checkedServiceServer.Ssh.SecondPwdCheck = false;
AssertEqual(false, InvokePrivateStatic<bool>("ShouldUseSecondPasswordCheck", checkedServiceServer, "stop"), "false keeps original stop command path");

AssertEqual(1, InvokePrivateStatic<int>("CountSecondPasswordPrompts", "Authentication as: mes_test\r\nPassword:"), "english second password prompt detected");
AssertEqual(1, InvokePrivateStatic<int>("CountSecondPasswordPrompts", "认证用户 mes_test\r\n密码："), "chinese second password prompt detected");
AssertEqual(2, InvokePrivateStatic<int>("CountSecondPasswordPrompts", "Password:\r\nAuthentication failure\r\nPassword:"), "repeated second password prompt detected");
AssertEqual(0, InvokePrivateStatic<int>("CountSecondPasswordPrompts", "AUTHENTICATION COMPLETE"), "completed authentication has no password prompt");
AssertEqual(-1, InvokePrivateStatic<int>("ParseSecondPasswordExitCode", "command echoed without completion marker"), "missing interactive exit marker returns sentinel");
AssertEqual(1, InvokePrivateStatic<int>("ParseSecondPasswordExitCode", "\r\n__PLANTUMES_EXIT__=1\r\n"), "interactive nonzero exit code parsed");
AssertEqual(0, InvokePrivateStatic<int>("ParseSecondPasswordExitCode", "AUTHENTICATION COMPLETE\r\n__PLANTUMES_EXIT__=0\r\n"), "interactive success exit code parsed without prompt");
var wrappedServiceCommand = InvokePrivateStatic<string>("BuildSecondPasswordCommand", "systemctl stop 'plantu-mes'");
AssertContains("systemctl stop 'plantu-mes'", wrappedServiceCommand, "interactive command keeps service command");
AssertContains("__PLANTUMES_EXIT__", wrappedServiceCommand, "interactive command appends exit marker");
AssertNotContains("secret-value", wrappedServiceCommand, "interactive command never contains password");
AssertNotContains("secret-value", InvokePrivateStatic<string>("RedactSecondPassword", "Password: secret-value", "secret-value"), "interactive output redacts password");
var secondPasswordLogs = new List<string>();
var secondPasswordPipeline = new ReleasePipeline(new ReleaseConfig(), secondPasswordLogs.Add);
var secondPasswordResult = InvokePrivateInstance<CommandResult>(
    secondPasswordPipeline,
    "SecondPasswordCommandResult",
    0,
    "terminal banner\r\nPassword: secret-value\r\nAUTHENTICATION COMPLETE\r\n__PLANTUMES_EXIT__=0",
    "secret-value");
AssertEqual(0, secondPasswordLogs.Count, "interactive terminal output is not written to release log");
AssertNotContains("secret-value", secondPasswordResult.Output, "interactive command result keeps password redacted");

var connectionTestServers = new[]
{
    TestServer("mes-1", "plantu-mes-prd"),
    TestServer("mes-2", "plantu-mes-job"),
};
var connectionTestLogs = new List<string>();
var connectionTestCommands = new List<string>();
await InvokeRemoteConnectionTestAsync(connectionTestServers, (server, command, _) =>
{
    connectionTestCommands.Add($"{server.DisplayName}:{command}");
    return Task.FromResult(new CommandResult(0, command.StartsWith("systemctl", StringComparison.Ordinal) ? "active\n" : "PLANTUMES_RELEASE_CONSOLE_SSH_OK\n"));
}, connectionTestLogs.Add);
AssertEqual("mes-1:echo PLANTUMES_RELEASE_CONSOLE_SSH_OK", connectionTestCommands[0], "connection test checks first server ssh first");
AssertEqual("mes-1:systemctl is-active 'plantu-mes-prd'", connectionTestCommands[1], "connection test checks first server service second");
AssertEqual("mes-2:echo PLANTUMES_RELEASE_CONSOLE_SSH_OK", connectionTestCommands[2], "connection test checks second server ssh third");
AssertEqual("mes-2:systemctl is-active 'plantu-mes-job'", connectionTestCommands[3], "connection test checks second server service fourth");
AssertEqual("[mes-1] SSH 连接正常", connectionTestLogs[0], "connection test logs first server ssh");
AssertEqual("[mes-1] plantu-mes-prd 状态: active", connectionTestLogs[1], "connection test logs first server service");
AssertEqual("[mes-2] SSH 连接正常", connectionTestLogs[2], "connection test logs second server ssh");
AssertEqual("[mes-2] plantu-mes-job 状态: active", connectionTestLogs[3], "connection test logs second server service");

var inactiveError = await CaptureExceptionAsync<InvalidOperationException>(() => InvokeRemoteConnectionTestAsync(
    new[] { TestServer("mes-inactive", "plantu-mes-prd") },
    (_, command, _) => Task.FromResult(new CommandResult(command.StartsWith("systemctl", StringComparison.Ordinal) ? 3 : 0, command.StartsWith("systemctl", StringComparison.Ordinal) ? "inactive\n" : "ok\n")),
    _ => { }));
AssertContains("mes-inactive", inactiveError.Message, "inactive service error includes server name");
AssertContains("plantu-mes-prd", inactiveError.Message, "inactive service error includes service name");
AssertContains("inactive", inactiveError.Message, "inactive service error includes status");

var sshError = await CaptureExceptionAsync<InvalidOperationException>(() => InvokeRemoteConnectionTestAsync(
    new[] { TestServer("mes-offline", "plantu-mes-prd") },
    (_, _, _) => Task.FromResult(new CommandResult(255, "connection refused")),
    _ => { }));
AssertContains("mes-offline", sshError.Message, "ssh error includes server name");

var sshException = await CaptureExceptionAsync<InvalidOperationException>(() => InvokeRemoteConnectionTestAsync(
    new[] { TestServer("mes-timeout", "plantu-mes-prd") },
    (_, _, _) => throw new InvalidOperationException("连接超时"),
    _ => { }));
AssertContains("mes-timeout", sshException.Message, "ssh exception includes server name");
AssertContains("连接超时", sshException.Message, "ssh exception keeps original reason");

var serviceException = await CaptureExceptionAsync<InvalidOperationException>(() => InvokeRemoteConnectionTestAsync(
    new[] { TestServer("mes-service-error", "plantu-mes-prd") },
    (_, command, _) => command.StartsWith("systemctl", StringComparison.Ordinal)
        ? throw new InvalidOperationException("命令执行失败")
        : Task.FromResult(new CommandResult(0, "ok\n")),
    _ => { }));
AssertContains("mes-service-error", serviceException.Message, "service exception includes server name");
AssertContains("plantu-mes-prd", serviceException.Message, "service exception includes service name");
AssertContains("命令执行失败", serviceException.Message, "service exception keeps original reason");

var originalPath = Environment.GetEnvironmentVariable("PATH");
try
{
    Environment.SetEnvironmentVariable("PATH", @"C:\Windows\System32;C:\Tools\bin");
    var backendEnvironment = ReleasePipeline.CreateBackendEnvironmentVariables(@"C:\Program Files\RedHat\jdk-10.0.2");
    AssertEqual(@"C:\Program Files\RedHat\jdk-10.0.2\bin;C:\Windows\System32;C:\Tools\bin", backendEnvironment["PATH"], "backend environment preserves system PATH");
}
finally
{
    Environment.SetEnvironmentVariable("PATH", originalPath);
}

Console.WriteLine("LogExtractionTests passed");

static void AssertEqual<T>(T expected, T actual, string name)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{name}: expected '{expected}', got '{actual}'");
    }
}

static void AssertContains(string expected, string actual, string name)
{
    if (!actual.Contains(expected, StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"{name}: expected to contain '{expected}', got '{actual}'");
    }
}

static void AssertNotContains(string unexpected, string actual, string name)
{
    if (actual.Contains(unexpected, StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"{name}: expected not to contain '{unexpected}', got '{actual}'");
    }
}

static bool HasProperty(object target, string propertyName)
{
    return target.GetType().GetProperty(propertyName) != null;
}

static string? GetStringProperty(object target, string propertyName)
{
    return target.GetType().GetProperty(propertyName)?.GetValue(target) as string;
}

static T InvokePrivateStatic<T>(string methodName, params object[] arguments)
{
    var method = typeof(ReleasePipeline).GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
        ?? throw new InvalidOperationException($"ReleasePipeline.{methodName} was not found");
    return (T)(method.Invoke(null, arguments)
        ?? throw new InvalidOperationException($"ReleasePipeline.{methodName} returned null"));
}

static T InvokePrivateInstance<T>(object target, string methodName, params object[] arguments)
{
    var method = target.GetType().GetMethod(methodName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
        ?? throw new InvalidOperationException($"{target.GetType().Name}.{methodName} was not found");
    return (T)(method.Invoke(target, arguments)
        ?? throw new InvalidOperationException($"{target.GetType().Name}.{methodName} returned null"));
}

static int GetIntProperty(object target, string propertyName)
{
    return (int)(target.GetType().GetProperty(propertyName)?.GetValue(target) ?? 0);
}

static async Task AssertThrowsAsync<TException>(Func<Task> action, string name) where TException : Exception
{
    try
    {
        await action();
        throw new InvalidOperationException($"{name}: expected {typeof(TException).Name}");
    }
    catch (TException)
    {
    }
}

static async Task<TException> CaptureExceptionAsync<TException>(Func<Task> action) where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException ex)
    {
        return ex;
    }

    throw new InvalidOperationException($"expected {typeof(TException).Name}");
}

static async Task InvokeRemoteConnectionTestAsync(
    IReadOnlyList<RemoteServerConfig> servers,
    Func<RemoteServerConfig, string, CancellationToken, Task<CommandResult>> execute,
    Action<string> log)
{
    var method = typeof(ReleasePipeline).GetMethod("TestRemoteConnectionsAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
        ?? throw new InvalidOperationException("ReleasePipeline.TestRemoteConnectionsAsync was not found");
    try
    {
        await (Task)(method.Invoke(null, new object?[] { servers, execute, log, CancellationToken.None, null })
            ?? throw new InvalidOperationException("ReleasePipeline.TestRemoteConnectionsAsync returned null"));
    }
    catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        throw;
    }
}

static void AssertThrows<TException>(Action action, string name) where TException : Exception
{
    try
    {
        action();
        throw new InvalidOperationException($"{name}: expected {typeof(TException).Name}");
    }
    catch (TException)
    {
    }
}

static RemoteServerConfig TestServer(string name, string serviceName = "mes")
{
    return new RemoteServerConfig
    {
        Name = name,
        ServiceName = serviceName,
        Ssh = new SshConfig { Host = name, Username = "u", Password = "p" },
        Server = new ServerConfig { BuildPath = "/PlantUMes/MesServer" }
    };
}

static string MarkedRecord(string rid, string content, string beginEnd = "BEGIN")
{
    return string.Join(Environment.NewLine, new[]
    {
        "__LOG_FILE__=./meslog.log",
        "__LOG_LINE__=5",
        $"[SERVICE] HOST=[mesuat] RID=[{rid}] TID=[1] TIME=[2026-06-12 13:00:00.000] SVC=[SvcA] BEGIN_END=[{beginEnd}]",
        content,
        "__END_LOG_RECORD__",
    });
}

static void UpdateMax(ref int target, int value)
{
    while (true)
    {
        var current = target;
        if (value <= current) return;
        if (Interlocked.CompareExchange(ref target, value, current) == current) return;
    }
}

sealed class TestDisposableClient : IDisposable
{
    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        IsDisposed = true;
    }
}
