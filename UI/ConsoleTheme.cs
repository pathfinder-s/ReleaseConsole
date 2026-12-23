using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PlantUMESReleaseConsole;

// Argus v0.8.0 的半透明图层预先叠加到窗口底色上，供 WinForms 原生控件使用。
internal sealed class ConsoleTheme
{
    public static ConsoleTheme Dark { get; } = new(true);
    public static ConsoleTheme Light { get; } = new(false);

    private ConsoleTheme(bool dark)
    {
        IsDark = dark;
    }

    public bool IsDark { get; }
    public Color Window => Pick(0x202020, 0xf3f3f3);
    public Color Layer => Pick(0x282828, 0xf9f9f9);
    public Color Surface => Pick(0x2d2d2d, 0xffffff);
    public Color Control => Pick(0x353535, 0xfdfdfd);
    public Color Hover => Pick(0x3e3e3e, 0xebebeb);
    public Color Stroke => Pick(0x373737, 0xe2e2e2);
    public Color StrongStroke => Pick(0x484848, 0xd1d1d1);
    public Color Text => Pick(0xf1f2f6, 0x1b1c22);
    public Color Secondary => Pick(0xa9adbb, 0x5b5f6d);
    public Color Muted => Pick(0x6f7384, 0x8e92a0);
    public Color Accent => Pick(0x4cc2ff, 0x0067c0);
    public Color OnAccent => Pick(0x00213b, 0xffffff);
    public Color Success => Pick(0x4fd18b, 0x1f9d55);
    public Color Warning => Pick(0xf4b446, 0xc27a00);
    public Color Danger => Pick(0xff6a5c, 0xc42b1c);
    public Color Selected => Pick(0x2d3f48, 0xd4e3f1);
    public Color Frontend => Pick(0x9b8cff, 0x6a52ec);

    public Color ProfileColor(ProfileType type) => type switch
    {
        ProfileType.DEV => Pick(0x72b5ff, 0x155db0),
        ProfileType.TEST => Pick(0xc1a3ff, 0x6937b5),
        ProfileType.SIT => Pick(0x39d6de, 0x006973),
        ProfileType.UAT => Pick(0x54d98c, 0x146f3b),
        ProfileType.PROD => Pick(0xffae57, 0xa34800),
        _ => Muted
    };

    private Color Pick(int dark, int light) => Color.FromArgb((IsDark ? dark : light) | (255 << 24));

    public void ApplyTitleBar(Form window)
    {
        if (!window.IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        var dark = IsDark ? 1 : 0;
        const int immersiveDarkMode = 20;
        DwmSetWindowAttribute(window.Handle, immersiveDarkMode, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
}

internal static class ConsoleIcons
{
    // Lucide 的白色透明图标以三倍分辨率嵌入，主题和 DPI 变化时再着色。
    public static Bitmap Create(string name, Color color, int size)
    {
        using var stream = typeof(ConsoleIcons).Assembly.GetManifestResourceStream(
            $"PlantUMESReleaseConsole.UI.Icons.{name}.png") ?? throw new ArgumentException($"图标不存在：{name}");
        using var original = new Bitmap(stream);
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix
        {
            Matrix00 = color.R / 255f,
            Matrix11 = color.G / 255f,
            Matrix22 = color.B / 255f
        });
        var result = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(result);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(original, new Rectangle(0, 0, size, size), 0, 0,
            original.Width, original.Height, GraphicsUnit.Pixel, attributes);
        return result;
    }
}
