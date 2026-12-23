using System.Text.RegularExpressions;

namespace PlantUMESReleaseConsole;

// 只格式化界面明确需要的字段。原始配置与连接串不进入展示、提示或搜索。
internal static class ConfigurationDisplay
{
    private const string Missing = "未配置";
    private const string Hidden = "已隐藏";

    public static string Provider(string? provider)
    {
        return DatabaseConnectionFactory.NormalizeProvider(provider) switch
        {
            "oracle" => "Oracle",
            "mysql" => "MySQL",
            "sqlserver" => "SQL Server",
            "vastbase" => "Vastbase",
            "" => Missing,
            _ => "未知类型"
        };
    }

    public static string Identifier(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return Missing;
        return Regex.IsMatch(input, @"\A[\p{L}\p{N}_.#$+() -]+\z") ? input : Hidden;
    }

    public static string Host(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return Missing;
        return Uri.CheckHostName(input) == UriHostNameType.Unknown ? Hidden : input;
    }

    public static string FilePath(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return Missing;
        if (input.IndexOfAny([';', '=', '@', '\r', '\n', '?', '#']) >= 0 ||
            input.Contains("://", StringComparison.Ordinal)) return Hidden;

        return Regex.Replace(input, @"([\\/](?:users|home)[\\/])[^\\/]+", "$1…", RegexOptions.IgnoreCase);
    }

    public static string VersionPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return Missing;
        return pattern.IndexOfAny([';', '=', '@', ':', '\r', '\n']) >= 0 ? Hidden : pattern;
    }
}
