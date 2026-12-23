using System.IO.Compression;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security;
using PlantUMESReleaseConsole;

var msbuild = args.FirstOrDefault() ?? @"D:\apps\vs2017\IDE\MSBuild\15.0\Bin\MSBuild.exe";
if (!File.Exists(msbuild)) throw new FileNotFoundException("Pass an installed MSBuild.exe as the first argument.", msbuild);

var tests = new (string Name, Func<Task> Run)[]
{
    ("Uses WIPM primary output instead of stale client copy", UsesWipmPrimaryOutput),
    ("Maps assembly filename and preserves third-party dependencies", MapsAssemblyFilename),
    ("Leaves ignored module and dependencies untouched", PreservesIgnoredOutput),
    ("Packages the synchronized WIPM DLL in the ZIP", PackagesWipmPrimaryOutput),
    ("Rejects missing primary output announcement", () => RejectsInvalidBuild(FixtureFailure.MissingAnnouncement, "PlantU.WIPM")),
    ("Rejects missing primary output file", () => RejectsInvalidBuild(FixtureFailure.MissingFile, "PlantU.WIPM")),
    ("Rejects competing primary assembly filenames", () => RejectsInvalidBuild(FixtureFailure.DuplicateFilename, "PlantU.WIPM.dll"))
};
var failures = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}
if (failures != 0) return 1;
Console.WriteLine($"All {tests.Length} frontend build regression tests passed.");
return 0;

async Task UsesWipmPrimaryOutput()
{
    using var fixture = new BuildFixture(msbuild);
    await fixture.Build();
    Equal(false, fixture.Summary.Any(line => line.Contains("前端主产物同步") || line.Contains("前端忽略模块")), "overview omits per-project details");
    Equal(true, fixture.Frontend.Any(line => line.Contains("前端主产物同步: PlantU.WIPM")), "frontend keeps synchronization details");
    var candidates = fixture.Candidates();
    var wipm = candidates.Single(candidate => candidate.FileName == "PlantU.WIPM.dll");
    Equal("NEW WIPM", File.ReadAllText(wipm.SourcePath).Trim(), "candidate content");
    Equal("NEW WIPM", File.ReadAllText(fixture.ProjectOutput("PlantU.WIPM", "PlantU.WIPM.dll")).Trim(), "primary project output");
    Equal(fixture.ClientOutput("PlantU.WIPM.dll"), wipm.SourcePath, "candidate preserves configured output directory");
    Equal(true, wipm.Selected, "default WIPM selection");
}

async Task MapsAssemblyFilename()
{
    using var fixture = new BuildFixture(msbuild);
    await fixture.Build();
    var candidates = fixture.Candidates();
    var wafm = candidates.Single(candidate => candidate.FileName == "PlantU.WAFM.dll");
    Equal("NEW WAFM", File.ReadAllText(wafm.SourcePath).Trim(), "CUST.WAFM assembly content");
    Equal(fixture.ClientOutput("PlantU.WAFM.dll"), wafm.SourcePath, "CUST.WAFM assembly filename in configured output directory");
    var dependency = candidates.Single(candidate => candidate.FileName == "ThirdParty.dll");
    Equal(fixture.ClientOutput("ThirdParty.dll"), dependency.SourcePath, "dependency path");
    Equal(false, dependency.Selected, "dependency is optional");
}

async Task PreservesIgnoredOutput()
{
    using var fixture = new BuildFixture(msbuild);
    await fixture.Build();
    var ignored = fixture.Candidates().Single(candidate => candidate.FileName == "Ignored.Module.dll");
    Equal("STALE IGNORED", File.ReadAllText(ignored.SourcePath).Trim(), "existing ignored DLL remains untouched");
    Equal(false, ignored.Selected, "ignored dependency remains optional");
    Equal(false, File.Exists(fixture.ProjectOutput("Ignored.Module", "Ignored.Module.dll")), "ignored project must never execute its throwing target");
}

async Task PackagesWipmPrimaryOutput()
{
    using var fixture = new BuildFixture(msbuild);
    await fixture.Build();
    var selectedFiles = fixture.Candidates().Where(candidate => candidate.Selected).Select(candidate => candidate.SourcePath).ToList();
    Equal("NEW WIPM", fixture.ReplaceAndReadZip(selectedFiles), "packaged ZIP WIPM content");
}

async Task RejectsInvalidBuild(FixtureFailure failure, string diagnostic)
{
    using var fixture = new BuildFixture(msbuild, failure);
    try
    {
        await fixture.Build(logErrors: false);
        fixture.Candidates();
    }
    catch (Exception ex) when ((ex is InvalidOperationException || ex is FileNotFoundException)
        && ex.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase))
    {
        Equal("OLD WIPM", File.ReadAllText(fixture.ClientOutput("PlantU.WIPM.dll")).Trim(), "invalid build must not partially copy WIPM");
        Equal("OLD WAFM", File.ReadAllText(fixture.ClientOutput("PlantU.WAFM.dll")).Trim(), "invalid build must not partially copy WAFM");
        return;
    }
    throw new InvalidOperationException($"Expected rejection naming '{diagnostic}' for {failure}.");
}

static void Equal<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{message}: expected '{expected}', actual '{actual}'");
}

enum FixtureFailure { None, MissingAnnouncement, MissingFile, DuplicateFilename }

sealed class BuildFixture : IDisposable
{
    private const string ClientId = "{00000000-0000-0000-0000-000000000001}";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PlantUMesFrontendTests", Guid.NewGuid().ToString("N"));
    private readonly ReleasePipeline _pipeline;
    private readonly List<string> _log = new();
    public List<string> Summary { get; } = new();
    public IReadOnlyList<string> Frontend => _log;

    public BuildFixture(string msbuild, FixtureFailure failure = FixtureFailure.None)
    {
        Directory.CreateDirectory(_root);
        var projects = new[]
        {
            (Name: "PlantUMesClient", File: "PlantUMesClient.exe", Content: "NEW CLIENT", Id: ClientId),
            (Name: "PlantU.WIPM", File: "PlantU.WIPM.dll", Content: "NEW WIPM", Id: "{00000000-0000-0000-0000-000000000002}"),
            (Name: "CUST.WAFM", File: failure == FixtureFailure.DuplicateFilename ? "PlantU.WIPM.dll" : "PlantU.WAFM.dll", Content: "NEW WAFM", Id: "{00000000-0000-0000-0000-000000000003}"),
            (Name: "Ignored.Module", File: "Ignored.Module.dll", Content: "NEVER", Id: "{00000000-0000-0000-0000-000000000004}")
        };
        var solution = new List<string>
        {
            "Microsoft Visual Studio Solution File, Format Version 12.00",
            "# Visual Studio 15"
        };
        foreach (var project in projects)
        {
            WriteProject(project.Name, project.File, project.Content, project.Id, failure);
            solution.Add($"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{project.Name}\", \"{project.Name}\\{project.Name}.csproj\", \"{project.Id}\"");
            if (project.Id != ClientId)
            {
                solution.Add("\tProjectSection(ProjectDependencies) = postProject");
                solution.Add($"\t\t{ClientId} = {ClientId}");
                solution.Add("\tEndProjectSection");
            }
            solution.Add("EndProject");
        }
        solution.Add("Global");
        solution.Add("\tGlobalSection(SolutionConfigurationPlatforms) = preSolution");
        solution.Add("\t\tDebug|Any CPU = Debug|Any CPU");
        solution.Add("\tEndGlobalSection");
        solution.Add("\tGlobalSection(ProjectConfigurationPlatforms) = postSolution");
        foreach (var project in projects)
        {
            solution.Add($"\t\t{project.Id}.Debug|Any CPU.ActiveCfg = Debug|Any CPU");
            solution.Add($"\t\t{project.Id}.Debug|Any CPU.Build.0 = Debug|Any CPU");
        }
        solution.Add("\tEndGlobalSection");
        solution.Add("EndGlobal");
        var solutionPath = Path.Combine(_root, "Fixture.sln");
        File.WriteAllLines(solutionPath, solution);

        var config = new ReleaseConfig { WorkDir = _root };
        config.Build.Env.Msbuild = msbuild;
        config.Build.Frontend.SolutionPath = solutionPath;
        config.Build.Frontend.BuildOutputDir = Path.Combine(_root, "PlantUMesClient", "bin", "Debug");
        config.Build.Frontend.DefaultReplaceFiles = new() { "PlantUMesClient.exe", "PlantU.WIPM.dll", "PlantU.WAFM.dll" };
        config.Build.Frontend.IgnoreModules = new() { "Ignored.Module" };
        _pipeline = new ReleasePipeline(config, Summary.Add, line => { lock (_log) _log.Add(line); });
    }

    public string ProjectOutput(string project, string file) => Path.Combine(_root, project, "bin", "Debug", file);
    public string ClientOutput(string file) => ProjectOutput("PlantUMesClient", file);

    public async Task Build(bool logErrors = true)
    {
        // Build only the temporary fixture. The production wrapper closes the user's client and debugger.
        var method = typeof(ReleasePipeline).GetMethod("BuildFrontendCoreAsync", PrivateInstance)!;
        try { await (Task)method.Invoke(_pipeline, new object[] { CancellationToken.None })!; }
        catch
        {
            if (logErrors) lock (_log) foreach (var line in _log) Console.Error.WriteLine(line);
            throw;
        }
    }

    public IReadOnlyList<FrontendReplaceCandidate> Candidates()
    {
        var method = typeof(ReleasePipeline).GetMethod("GetFrontendReplaceCandidates", PrivateInstance)!;
        try { return (IReadOnlyList<FrontendReplaceCandidate>)method.Invoke(_pipeline, null)!; }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    public string ReplaceAndReadZip(IReadOnlyList<string> selectedFiles)
    {
        var extractDir = Path.Combine(_root, "extracted");
        var clientDir = Path.Combine(extractDir, "Client");
        Directory.CreateDirectory(clientDir);
        File.WriteAllText(Path.Combine(clientDir, "PlantU.WIPM.dll"), "SERVER OLD WIPM");
        var method = typeof(ReleasePipeline).GetMethod("ReplaceFrontendFiles", PrivateInstance)!;
        method.Invoke(_pipeline, new object[] { extractDir, selectedFiles });
        var zipPath = Path.Combine(_root, "prepared.zip");
        ZipFile.CreateFromDirectory(extractDir, zipPath, CompressionLevel.Fastest, includeBaseDirectory: false);
        using var zip = ZipFile.OpenRead(zipPath);
        using var reader = new StreamReader(zip.GetEntry("Client/PlantU.WIPM.dll")!.Open());
        return reader.ReadToEnd().Trim();
    }

    private void WriteProject(string name, string file, string content, string id, FixtureFailure failure)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        var clientCopies = name == "PlantUMesClient"
            ? """
                  <WriteLinesToFile File="$(MSBuildProjectDirectory)\bin\Debug\PlantU.WIPM.dll" Lines="OLD WIPM" Overwrite="true" />
                  <WriteLinesToFile File="$(MSBuildProjectDirectory)\bin\Debug\PlantU.WAFM.dll" Lines="OLD WAFM" Overwrite="true" />
                  <WriteLinesToFile File="$(MSBuildProjectDirectory)\bin\Debug\ThirdParty.dll" Lines="DEPENDENCY" Overwrite="true" />
                  <WriteLinesToFile File="$(MSBuildProjectDirectory)\bin\Debug\Ignored.Module.dll" Lines="STALE IGNORED" Overwrite="true" />
              """
            : string.Empty;
        var ignoredError = name == "Ignored.Module" ? "<Error Text=\"Ignored project must not be built\" />" : string.Empty;
        var writeOutput = name == "PlantU.WIPM" && failure == FixtureFailure.MissingFile
            ? string.Empty
            : $"<WriteLinesToFile File=\"$(TargetPath)\" Lines=\"{content}\" Overwrite=\"true\" />";
        var announceOutput = name == "PlantU.WIPM" && failure == FixtureFailure.MissingAnnouncement
            ? string.Empty
            : "<Message Text=\"$(MSBuildProjectName) -&gt; $(TargetPath)\" Importance=\"high\" />";
        File.WriteAllText(Path.Combine(dir, name + ".csproj"), $$"""
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <ProjectGuid>{{id}}</ProjectGuid>
                <AssemblyName>{{SecurityElement.Escape(Path.GetFileNameWithoutExtension(file))}}</AssemblyName>
                <OutputType>{{(file.EndsWith(".exe") ? "WinExe" : "Library")}}</OutputType>
                <TargetPath>$(MSBuildProjectDirectory)\bin\Debug\{{file}}</TargetPath>
              </PropertyGroup>
              <Target Name="Rebuild">
                {{ignoredError}}
                <MakeDir Directories="$(MSBuildProjectDirectory)\bin\Debug" />
                {{writeOutput}}
                {{clientCopies}}
                {{announceOutput}}
              </Target>
              <Target Name="GetTargetPath" Returns="$(TargetPath)" />
              <Target Name="GetTargetFrameworks" />
            </Project>
            """);
    }

    public void Dispose()
    {
        var absoluteRoot = Path.GetFullPath(_root);
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PlantUMesFrontendTests")) + Path.DirectorySeparatorChar;
        if (!absoluteRoot.StartsWith(parent, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test cleanup path escaped its temporary directory.");
        Directory.Delete(absoluteRoot, recursive: true);
    }
}
