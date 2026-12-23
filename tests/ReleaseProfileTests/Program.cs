using System.Reflection;
using System.Text.Json;
using PlantUMESReleaseConsole;

var root = Directory.CreateTempSubdirectory("PlantUMES-ProfileTests-");
try
{
    var store = new ReleaseProfileStore(root.FullName);
    Equal(0, store.Discover().Count, "empty installation");
    Equal(true, store.ReadActive().IsDefault, "no active file");
    Equal(false, Directory.Exists(store.ConfigDirectory), "reading does not create configuration");

    WriteProfile(store.ConfigDirectory, "legacy");
    var legacy = store.ReadActive();
    Equal("legacy", legacy.LoadConfig().Database.Database, "legacy root");
    Equal(false, File.Exists(store.ProfilesPath), "root read does not activate a profile");

    WriteProfile(Path.Combine(store.ConfigDirectory, "prd"), "prd");
    var uatDirectory = Path.Combine(store.ConfigDirectory, "uat");
    WriteProfile(uatDirectory, "uat");
    File.WriteAllText(Path.Combine(uatDirectory, "release.local.config"), """
        { "remote": { "servers": [ { "name": "uat-local" } ] } }
        """);
    var incomplete = Directory.CreateDirectory(Path.Combine(store.ConfigDirectory, "partial"));
    File.WriteAllText(Path.Combine(incomplete.FullName, "release.config"), "{}");
    Equal("default,prd,uat", string.Join(",", store.Discover().Select(w => w.ProfileId)), "discover complete profiles");
    Equal(true, store.ReadActive().IsDefault, "do not guess production");

    File.WriteAllText(store.ProfilesPath, """
        # startup environment
        { "active": "UAT", }
        """);
    var uat = store.ReadActive();
    Equal("uat", uat.ProfileId, "canonical id");
    Equal("uat-local", uat.LoadConfig().Remote.EffectiveServers().Single().DisplayName, "local override");
    Equal("uat", uat.LoadConfig().Database.Database, "database in same directory");
    store.SaveActive("prd");
    var prd = new ReleaseProfileStore(root.FullName).ReadActive();
    Equal("prd", prd.LoadConfig().Remote.EffectiveServers().Single().DisplayName, "profile persisted across restart");
    Equal("prd", prd.LoadConfig().Database.Database, "no cross-profile database");
    Equal(0, Directory.GetFiles(store.ConfigDirectory, "*.tmp").Length, "temporary file cleanup");

    foreach (var workspace in new[] { legacy, uat, prd })
    {
        workspace.EnsureWorkFolders();
        var id = workspace.ProfileId;
        Equal(Path.Combine(root.FullName, "output", id), workspace.OutputDirectory, "output path");
        Equal(Path.Combine(root.FullName, "log", id), workspace.LogDirectory, "log path");
        Equal(Path.Combine(root.FullName, "backup", id), workspace.BackupDirectory, "backup path");
        Equal(Path.Combine(root.FullName, "temp", id), workspace.TempDirectory, "temp path");
        foreach (var path in new[] { workspace.OutputDirectory, workspace.LogDirectory, workspace.BackupDirectory,
                     Path.Combine(workspace.TempDirectory, "zip"), Path.Combine(workspace.TempDirectory, "unzip") })
        {
            using var marker = File.Open(Path.Combine(path, "same-name.txt"), FileMode.CreateNew);
        }
    }

    foreach (var id in new[] { "", "..", "../prd", @"C:\uat", "prd\na", "CON", "no-such-profile", "partial" })
    {
        Throws<InvalidDataException>(() => store.SaveActive(id));
        Equal("prd", store.ReadActive().ProfileId, "failed switch keeps previous selection");
    }
    foreach (var json in new[] { "{}", "null", """{"active":42}""", """{"active":"partial"}""", """{"active":"../prd"}""" })
    {
        File.WriteAllText(store.ProfilesPath, json);
        Throws<InvalidDataException>(() => store.ReadActive());
    }
    File.WriteAllText(store.ProfilesPath, "{");
    Throws<JsonException>(() => store.ReadActive());
    Equal(false, File.Exists(Path.Combine(incomplete.FullName, "database.config")), "missing database not synthesized");

    File.Delete(uat.DatabaseConfigPath);
    Throws<FileNotFoundException>(() => uat.LoadConfig());
    Equal(false, File.Exists(uat.DatabaseConfigPath), "missing database stays absent after loading");
    File.WriteAllText(uat.DatabaseConfigPath, "null");
    Throws<InvalidDataException>(() => uat.LoadConfig());
    File.WriteAllText(uat.DatabaseConfigPath, "{}");
    File.Delete(uat.ConfigPath);
    Throws<FileNotFoundException>(() => uat.LoadConfig());
    Equal(false, File.Exists(uat.ConfigPath), "missing release stays absent");
    File.WriteAllText(uat.ConfigPath, """{"remote":{"servers":[null]}}""");
    Throws<InvalidDataException>(() => uat.LoadConfig());
    File.WriteAllText(uat.ConfigPath, """{"build":null}""");
    Throws<InvalidDataException>(() => uat.LoadConfig());
    store.SaveActive("default");
    Equal("legacy", store.ReadActive().LoadConfig().Database.Database, "return to legacy root");

    await TestDeployOrder(prd);
    Console.WriteLine("ReleaseProfileTests passed");
}
finally
{
    root.Delete(recursive: true);
}

static void WriteProfile(string directory, string id)
{
    Directory.CreateDirectory(directory);
    File.WriteAllText(Path.Combine(directory, "release.config"), $$"""
        { "remote": { "servers": [ { "name": "{{id}}" } ] } }
        """);
    File.WriteAllText(Path.Combine(directory, "database.config"), $$"""
        { "database": "{{id}}", // test comments and trailing commas
        }
        """);
}

static async Task TestDeployOrder(ReleaseWorkspace workspace)
{
    // Exercise the actual sequencing loop with in-memory delegates. No SSH or DB access.
    var pipeline = new ReleasePipeline(workspace.LoadConfig(), _ => { }, workspace: workspace);
    var servers = new[] { new RemoteServerConfig { Name = "one" }, new RemoteServerConfig { Name = "two" } };
    var calls = new List<string>();
    var method = typeof(ReleasePipeline).GetMethod("DeployServersAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
    Task Run(Func<RemoteServerConfig, int, CancellationToken, Task> deploy, CancellationToken token = default)
        => (Task)method.Invoke(pipeline, new object[] { servers, deploy, token })!;
    Task Success(RemoteServerConfig server, int position, CancellationToken token)
    {
        Equal(server, servers[position - 1], "one-based progress follows deployment order");
        calls.Add(server.Name);
        return Task.CompletedTask;
    }

    await Run(Success);
    Equal("one,two", string.Join(",", calls), "default sequence");
    calls.Clear();
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    pipeline.DeploymentProgress = (completed, count, name) => calls.Add($"{completed}/{count} {name}");
    pipeline.BeforeNextServerAsync = (completed, _) =>
    {
        calls.Add($"pause {completed}");
        return gate.Task;
    };
    var paused = Run(Success);
    Equal("0/2 one,one,pause 1", string.Join(",", calls), "pause after successful server");
    gate.SetResult();
    await paused;
    Equal("0/2 one,one,pause 1,1/2 two,two", string.Join(",", calls), "resume without repeating");

    calls.Clear();
    using var cancellation = new CancellationTokenSource();
    pipeline.BeforeNextServerAsync = (_, _) =>
    {
        cancellation.Cancel();
        return Task.CompletedTask;
    };
    try
    {
        await Run(Success, cancellation.Token);
        throw new Exception("Expected cancellation between servers");
    }
    catch (OperationCanceledException)
    {
        Equal("0/2 one,one", string.Join(",", calls), "stop between servers");
    }
    calls.Clear();
    try
    {
        await Run((_, _, _) => throw new IOException("mock failure"));
        throw new Exception("Expected deployment error");
    }
    catch (IOException)
    {
        Equal("0/2 one", string.Join(",", calls), "abort on first failure");
    }
}

static void Equal<T>(T expected, T actual, string name)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
}

static void Throws<T>(Action action) where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}
