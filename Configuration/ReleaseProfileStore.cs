using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PlantUMESReleaseConsole;

public sealed class ReleaseProfileStore
{
    private readonly string _baseDirectory;

    private sealed class ProfileFile
    {
        public string? Active { get; set; }
        public List<Profile> Profiles { get; set; } = [];
        [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    }

    private sealed class Profile
    {
        public string Id { get; set; } = "";
        public string? Name { get; set; }
        public ProfileType? Type { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<ProfileType>(allowIntegerValues: false) },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public ReleaseProfileStore(string baseDirectory)
    {
        _baseDirectory = Path.GetFullPath(baseDirectory);
        DefaultWorkspace = new ReleaseWorkspace(_baseDirectory, ReleaseWorkspace.DefaultId);
    }

    public ReleaseWorkspace DefaultWorkspace { get; }
    public string ConfigDirectory => DefaultWorkspace.ConfigDirectory;
    public string ProfilesPath => Path.Combine(ConfigDirectory, "profiles.json");

    public IReadOnlyList<ReleaseWorkspace> Discover() =>
        ListProfiles().Where(workspace => workspace.HasConfigFiles).ToArray();

    internal IReadOnlyList<ReleaseWorkspace> ListProfiles() => Workspaces(ReadFile());

    // 保留手工放入的目录。管理页也列出缺文件的环境，便于打开目录修复。
    private List<ReleaseWorkspace> Workspaces(ProfileFile file)
    {
        var profiles = file.Profiles.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        if (DefaultWorkspace.HasConfigFiles)
            profiles.TryAdd(ReleaseWorkspace.DefaultId, new Profile { Id = ReleaseWorkspace.DefaultId });
        if (Directory.Exists(ConfigDirectory))
        {
            foreach (var directory in Directory.EnumerateDirectories(ConfigDirectory))
            {
                var id = Path.GetFileName(directory).ToLowerInvariant();
                if (IsValidId(id) && id != ReleaseWorkspace.DefaultId)
                    profiles.TryAdd(id, new Profile { Id = id });
            }
        }
        return profiles.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(p => new ReleaseWorkspace(_baseDirectory, p.Id, p.Name, p.Type)).ToList();
    }

    private ProfileFile ReadFile()
    {
        string json;
        try { json = File.ReadAllText(ProfilesPath); }
        catch (FileNotFoundException) { return new ProfileFile { Active = ReleaseWorkspace.DefaultId }; }
        catch (DirectoryNotFoundException) { return new ProfileFile { Active = ReleaseWorkspace.DefaultId }; }

        ProfileFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ProfileFile>(ReleaseConfig.StripHashCommentsForConfig(json), JsonOptions);
        }
        catch (JsonException ex) when (ex.Path == "$.active")
        {
            throw new InvalidDataException("profiles.json 中的 active 必须是环境标识", ex);
        }
        if (file?.Active == null || !IsValidId(file.Active) || file.Profiles == null)
            throw new InvalidDataException("请检查 profiles.json 的 active 和 profiles");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in file.Profiles)
        {
            if (profile == null || !IsValidId(profile.Id) || !ids.Add(profile.Id))
                throw new InvalidDataException("profiles.json 中的环境标识无效或重复");
            profile.Id = profile.Id.ToLowerInvariant();
        }
        return file;
    }

    public ReleaseWorkspace ReadActive()
    {
        var file = ReadFile();
        if (!File.Exists(ProfilesPath)) return DefaultWorkspace;
        return Resolve(file, file.Active!);
    }

    public void SaveActive(string profileId)
    {
        ProfileFile file;
        try { file = ReadFile(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            // 只有明确选中一个可用目录时才允许恢复清单，原文件留存以便找回元数据。
            file = new ProfileFile();
            Resolve(file, profileId);
            File.Copy(ProfilesPath, Path.Combine(ConfigDirectory, $"profiles.{Guid.NewGuid():N}.bak"));
        }
        file.Active = Resolve(file, profileId).ProfileId;
        Save(file);
    }

    internal ReleaseWorkspace SaveProfile(string id, string name, ProfileType type, bool create)
    {
        id = id.Trim().ToLowerInvariant();
        if (!IsValidId(id) || create && id == ReleaseWorkspace.DefaultId)
            throw new InvalidDataException("标识须以字母或数字开头，仅支持字母、数字、下划线和短横线，不能使用保留名。");
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("请填写环境名称。");
        var file = ReadFile();
        var profile = file.Profiles.Find(p => p.Id == id);
        var workspace = new ReleaseWorkspace(_baseDirectory, id, name, type);
        if (create)
        {
            if (profile != null || Directory.Exists(workspace.ConfigDirectory) || File.Exists(workspace.ConfigDirectory))
                throw new InvalidDataException("环境标识或目录已存在。");
            CreateTemplates(workspace);
        }
        if (profile == null)
        {
            profile = new Profile { Id = id };
            file.Profiles.Add(profile);
        }
        profile.Name = workspace.DisplayName;
        profile.Type = type;
        Save(file);
        return workspace;
    }

    private void CreateTemplates(ReleaseWorkspace workspace)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var staging = Directory.CreateDirectory(Path.Combine(ConfigDirectory, $".new-{Guid.NewGuid():N}"));
        try
        {
            var template = new ReleaseConfig();
            template.Remote.Servers.Add(new RemoteServerConfig());
            ReleaseConfig.Save(Path.Combine(staging.FullName, "release.config"), template);
            DatabaseConfig.Save(Path.Combine(staging.FullName, "database.config"), new DatabaseConfig());
            Directory.Move(staging.FullName, workspace.ConfigDirectory);
        }
        finally
        {
            if (Directory.Exists(staging.FullName))
            {
                File.Delete(Path.Combine(staging.FullName, "release.config"));
                File.Delete(Path.Combine(staging.FullName, "database.config"));
                staging.Delete();
            }
        }
    }

    private void Save(ProfileFile file)
    {
        // 第一次写入时将老目录补入清单，保留已有名称、类型和其他扩展字段。
        foreach (var workspace in Workspaces(file))
        {
            if (!workspace.HasConfigFiles || file.Profiles.Any(p => p.Id == workspace.ProfileId)) continue;
            file.Profiles.Add(new Profile
            {
                Id = workspace.ProfileId,
                Name = workspace.DisplayName,
                Type = workspace.Type
            });
        }
        var temporaryFile = Path.Combine(ConfigDirectory, $"profiles.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryFile, JsonSerializer.Serialize(file, JsonOptions) + Environment.NewLine);
            File.Move(temporaryFile, ProfilesPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }

    private ReleaseWorkspace Resolve(ProfileFile file, string profileId)
    {
        if (!IsValidId(profileId)) throw new InvalidDataException("环境标识无效");
        var id = profileId.ToLowerInvariant();
        var profile = file.Profiles.Find(p => p.Id == id);
        var workspace = new ReleaseWorkspace(_baseDirectory, id, profile?.Name, profile?.Type);
        if (!workspace.HasConfigFiles)
            throw new InvalidDataException($"环境 {id} 缺少 release.config 或 database.config，请检查 {workspace.ConfigDirectory}");
        return workspace;
    }

    private static bool IsValidId(string? id) =>
        id != null && Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")
        && !Regex.IsMatch(id, @"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
