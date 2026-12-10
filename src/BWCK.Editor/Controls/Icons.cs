using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BWCK.Editor.Controls;

/// <summary>
/// Sparky's icon set (art/icons, ids from docs/ICON_SPEC.md), embedded as WPF resources.
/// <para>
/// Icons come as PNGs at 16/24/32/48 px. We pick the smallest PNG that covers the requested size at the screen's
/// DPI (24 DIP on a 150% screen → the 48 px file), so they're crisp on both normal and high-DPI monitors.
/// A missing id returns null and callers fall back to text, so a typo never breaks the UI.
/// </para>
/// </summary>
public static class Icons
{
    private static readonly int[] Sizes = { 16, 24, 32, 48 };
    private static readonly Dictionary<(string, int), ImageSource?> Cache = new();

    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    /// <summary>System DPI scale (1.0 = 96 DPI). Read once; per-monitor changes are rare enough to ignore.</summary>
    public static double Scale { get; } = ReadScale();

    private static double ReadScale()
    {
        try { return Math.Max(1.0, GetDpiForSystem() / 96.0); }
        catch { return 1.0; } // older Windows or non-Windows (design tools)
    }

    public static ImageSource? Get(string id, int dip = 24)
    {
        int needed = (int)Math.Ceiling(dip * Scale);
        int px = Sizes.FirstOrDefault(s => s >= needed);
        if (px == 0) px = Sizes[^1];
        if (Cache.TryGetValue((id, px), out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/Assets/Icons/{px}/{id}@{px}.png", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            img = bmp;
        }
        catch (Exception) { img = null; } // resource not found
        Cache[(id, px)] = img;
        return img;
    }

    /// <summary>An Image element of <paramref name="dip"/> × <paramref name="dip"/>, or null if the icon is missing.</summary>
    public static Image? Image(string id, int dip = 24)
    {
        var src = Get(id, dip);
        if (src == null) return null;
        var img = new Image { Source = src, Width = dip, Height = dip, SnapsToDevicePixels = true, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    /// <summary>Icon + text side by side (tab headers, buttons that keep a label). Text only if the icon is missing.</summary>
    public static object Labeled(string id, string text, int dip = 16)
    {
        var img = Image(id, dip);
        if (img == null) return text;
        img.Margin = new Thickness(0, 0, 5, 0);
        img.VerticalAlignment = VerticalAlignment.Center;
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(img);
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    /// <summary>Icon on its own if it exists, else the fallback text.</summary>
    public static object IconOr(string id, string fallback, int dip = 24) => (object?)Image(id, dip) ?? fallback;
}
