using System.Windows;
using System.Windows.Media;

namespace DreamAssistant.Desktop;

public static class ThemePalette
{
    private static readonly (string Key, string Dark, string Light)[] Tokens =
    [
        ("CanvasBrush", "#111214", "#F5F2EB"),
        ("TitleBarBrush", "#141518", "#EFECE4"),
        ("NavBrush", "#15161A", "#EDE9E0"),
        ("CardBrush", "#191B1F", "#FCFBF8"),
        ("ElevatedBrush", "#202329", "#F4F0E7"),
        ("HoverBrush", "#242830", "#EBE6DC"),
        ("SelectedBrush", "#272119", "#F6EAE7"),
        ("LineBrush", "#272A30", "#E2DDD3"),
        ("StrongLineBrush", "#353942", "#CFC8BC"),
        ("TextBrush", "#ECE9E2", "#1F1C18"),
        ("MutedBrush", "#9A968E", "#6A645B"),
        ("DimBrush", "#69665F", "#968F84"),
        ("AccentBrush", "#CFA15A", "#A63A2E"),
        ("AccentHoverBrush", "#DFB36E", "#BA4538"),
        ("AccentPressedBrush", "#B78942", "#8C2E24"),
        ("PrimaryTextBrush", "#15120C", "#FCFBF8"),
        ("TintBrush", "#292319", "#F5E5E2"),
        ("TintBorderBrush", "#524227", "#DFB3AC"),
        ("ErrorBrush", "#D86757", "#B5382B"),
        ("ErrorTintBrush", "#2B1B19", "#F8E5E3"),
        ("SuccessBrush", "#62B388", "#2D7A56"),
        ("SuccessTintBrush", "#17261F", "#E3F1EA"),
        ("WarningBrush", "#E09A48", "#B86D1B"),
        ("BrandStartBrush", "#CFA15A", "#BA4538"),
        ("BrandEndBrush", "#A63A2E", "#8C2E24"),
        ("BrandCutoutBrush", "#161411", "#953024"),
        ("BrandTextBrush", "#FCFBF8", "#FCFBF8"),
    ];

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush Solid(string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        return brush;
    }

    private static Dictionary<string, Brush> Create(bool light)
    {
        var brushes = Tokens.ToDictionary(t => t.Key, t => (Brush)Solid(light ? t.Light : t.Dark));
        var rim = new LinearGradientBrush(Parse(light ? "#FFFFFF" : "#3C372E"),
            Parse(light ? "#DFD9CE" : "#262930"), new Point(0, 0), new Point(0, 1));
        rim.Freeze();
        brushes.Add("TopHighlightBrush", rim);
        brushes.Add("BrandSealBgBrush", Gradient(light ? "#B94336" : "#262119", light ? "#8C2C21" : "#131210"));
        brushes.Add("BrandSealRimBrush", Gradient(light ? "#F3CFC8" : "#EAC784", light ? "#732118" : "#8C682F"));
        brushes.Add("BrandMarkBrush", Gradient(light ? "#FFFDF9" : "#F3D496", light ? "#F4DEC6" : "#C39042"));
        return brushes;

        static LinearGradientBrush Gradient(string start, string end)
        {
            var gradient = new LinearGradientBrush(Parse(start), Parse(end), new Point(0, 0), new Point(0, 1));
            gradient.Freeze();
            return gradient;
        }
    }

    private static readonly Dictionary<string, Brush> Dark = Create(false);
    private static readonly Dictionary<string, Brush> Light = Create(true);

    internal static IReadOnlyDictionary<string, Brush> Preview(string theme) => theme == "light" ? Light : Dark;

    public static void Apply(string theme)
    {
        var resources = Application.Current.Resources;
        foreach (var (key, brush) in Preview(theme))
            resources[key] = brush;
        var purple = RarityColors(theme, "紫");
        resources["PurpleTierFill"] = purple.Background;
        resources["PurpleTierText"] = purple.Foreground;
        resources["PurpleTierLine"] = purple.Dot;
    }

    private static (Brush, Brush, Brush) Tier(string dot, string text, string background) =>
        (Solid(dot), Solid(text), Solid(background));

    private static readonly (Brush, Brush, Brush)[] DarkTiers =
    [
        Tier("#9DA3AE", "#C5C9D2", "#22252B"),
        Tier("#5EC282", "#8CE0A9", "#18291F"),
        Tier("#61A6F5", "#8DC2FA", "#182433"),
        Tier("#B488F2", "#CEA9FA", "#241C33"),
        Tier("#E89B4B", "#F4BA7D", "#2E2216"),
        Tier("#E36B74", "#F4989F", "#2E191C")
    ];
    private static readonly (Brush, Brush, Brush)[] LightTiers =
    [
        Tier("#7B828E", "#525864", "#E9EBEF"),
        Tier("#2A8A4E", "#1F6E3C", "#E2F3E8"),
        Tier("#2870CC", "#1E59A6", "#E4EFFC"),
        Tier("#7D44C7", "#6831B3", "#EFE7FA"),
        Tier("#C46D1A", "#A3560D", "#FAEDE0"),
        Tier("#B93A47", "#9E2734", "#FAE5E7")
    ];

    public static (Brush Dot, Brush Foreground, Brush Background) RarityColors(string theme, string rarityKey)
    {
        int index = rarityKey switch
        {
            "优秀（绿）" or "优秀" or "绿" or "绿色" => 1,
            "精良（蓝）" or "精良" or "蓝" or "蓝色" => 2,
            "史诗（紫）" or "史诗" or "紫" or "紫色" => 3,
            "传说（橙）" or "传说" or "橙" or "橙色" => 4,
            "冥夜" or "邪灵" or "高阶" or "红紫" or "神器" or "上古" or "灵器" or "魂器" or
                "深渊" or "血咒" or "幽冥" or "欲劫" or "妄魇" => 5,
            _ => 0 // 普通 / 白
        };
        return (theme == "light" ? LightTiers : DarkTiers)[index];
    }
}
