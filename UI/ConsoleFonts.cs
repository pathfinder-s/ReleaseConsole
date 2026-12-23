namespace PlantUMESReleaseConsole;

// 与原型一样使用 96 DPI 下的逻辑像素。字体交给 WinForms 按显示器 DPI 缩放一次。
internal static class ConsoleFonts
{
    private static readonly Dictionary<(string Family, float Pixels, FontStyle Style), Font> Cache = new();
    public const float LogSize = 13;

    static ConsoleFonts()
    {
        // 只有 UI 线程使用这些共享字体，控件切换主题或销毁时不要单独释放。
        Application.ApplicationExit += (_, _) =>
        {
            foreach (var font in Cache.Values) font.Dispose();
            Cache.Clear();
        };
    }

    public static Font Ui(float pixels, bool bold = false) =>
        Get("Microsoft YaHei UI", pixels, bold ? FontStyle.Bold : FontStyle.Regular);

    public static Font Latin(float pixels, bool semibold = false) => semibold
        ? Get("Segoe UI Variable Text Semibold", pixels, fallback: "Segoe UI Semibold")
        : Get("Segoe UI Variable Text", pixels);

    public static Font Version(float pixels) =>
        Get("Segoe UI Variable Display Semibold", pixels, fallback: "Segoe UI Semibold");

    public static Font Mono(float pixels = LogSize) => Get("Cascadia Mono", pixels, fallback: "Consolas");

    private static Font Get(string family, float pixels, FontStyle style = FontStyle.Regular, string fallback = "Segoe UI")
    {
        var key = (family, pixels, style);
        if (Cache.TryGetValue(key, out var font)) return font;

        var points = pixels * 72f / 96f;
        font = new Font(family, points, style);
        // GDI 的字体名可能被截到 31 个字符。缺少字体时 System.Drawing 会静默替换字体。
        if (!family.StartsWith(font.Name, StringComparison.OrdinalIgnoreCase))
        {
            font.Dispose();
            font = new Font(fallback, points, style);
        }
        Cache.Add(key, font);
        return font;
    }
}
