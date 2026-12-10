using System.Windows.Media;

// WinForms 的隐式 using 会带进 System.Drawing.Color，这里明确要用 WPF 的
using Color = System.Windows.Media.Color;

namespace MemoVaultNote.Services;

/// <summary>便签的配色：颜色只影响卡片底色与色点，不写回服务器。</summary>
public static class NotePalette
{
    public sealed class Swatch
    {
        public Swatch(string key, string name, Color tint)
        {
            Key = key;
            Name = name;
            Tint = tint;
        }

        public string Key { get; }

        public string Name { get; }

        public Color Tint { get; }
    }

    public static readonly Swatch[] All =
    {
        new("slate", "石墨", Color.FromRgb(0x94, 0xA3, 0xB8)),
        new("amber", "琥珀", Color.FromRgb(0xFB, 0xBF, 0x24)),
        new("rose", "玫红", Color.FromRgb(0xFB, 0x71, 0x85)),
        new("emerald", "翡翠", Color.FromRgb(0x34, 0xD3, 0x99)),
        new("sky", "天蓝", Color.FromRgb(0x38, 0xBD, 0xF8)),
        new("violet", "紫罗兰", Color.FromRgb(0xA7, 0x8B, 0xFA)),
        new("lime", "青柠", Color.FromRgb(0xA3, 0xE6, 0x35)),
    };

    /// <summary>按 key 取颜色；未知 key 返回 null。</summary>
    public static Color? Find(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;

        foreach (var swatch in All)
        {
            if (swatch.Key == key) return swatch.Tint;
        }

        return null;
    }

    /// <summary>把底色往某个颜色上偏一点，得到「同一块深色卡片上的不同色调」。</summary>
    public static Color Blend(Color baseColor, Color tint, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);

        byte Mix(byte a, byte b) =>
            (byte)Math.Round(a + (b - a) * amount);

        return Color.FromRgb(
            Mix(baseColor.R, tint.R),
            Mix(baseColor.G, tint.G),
            Mix(baseColor.B, tint.B));
    }
}
