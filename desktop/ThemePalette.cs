using System.ComponentModel;
using System.Windows.Media;

namespace SharedChat;

internal enum AppTheme { Light, Dark, Lagoon }

// Brushes in App.xaml stay live even on messages and dialogs created in code.
public sealed class ThemePalette : INotifyPropertyChanged
{
    internal AppTheme Theme { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Apply(AppTheme theme)
    {
        if (Theme == theme) return;
        Theme = theme;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private Color Pick(uint light, uint dark, uint lagoon)
    {
        uint rgb = Theme switch { AppTheme.Dark => dark, AppTheme.Lagoon => lagoon, _ => light };
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    public Color Ink     => Pick(0x1C2039, 0xF5F5FF, 0x0B3046);
    public Color Muted   => Pick(0x5C627B, 0xBBC2DA, 0x355C70);
    public Color Accent  => Pick(0x5547C7, 0xC4BDFF, 0x006561);
    // Primary is paired with white text, Accent sits on light or dark surfaces.
    public Color Primary => Pick(0x594AD2, 0x6554D9, 0x006F69);
    public Color Tint    => Pick(0xF0EEFF, 0x353156, 0xC6F3E9);
    public Color Surface => Pick(0xFFFFFF, 0x212539, 0xF8FFFD);
    public Color Canvas  => Pick(0xF6F7FC, 0x151827, 0xE2F2FA);
    public Color Outline => Pick(0xDADEEA, 0x474F69, 0xA7CED6);
}
