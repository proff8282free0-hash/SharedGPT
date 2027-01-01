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

    public Color Ink     => Pick(0x192338, 0xF1F4FA, 0x0B3046);
    public Color Muted   => Pick(0x52617A, 0xB6C2D8, 0x355C70);
    public Color Accent  => Pick(0x3549AE, 0xB0BEFF, 0x006561);
    // Primary is paired with white text, Accent sits on light or dark surfaces.
    public Color Primary => Pick(0x4556CA, 0x5360CC, 0x006F69);
    public Color Tint    => Pick(0xE8EDFF, 0x2A365C, 0xC6F3E9);
    public Color Surface => Pick(0xFFFFFF, 0x1C2535, 0xF8FFFD);
    public Color Canvas  => Pick(0xF1F4FA, 0x111927, 0xE2F2FA);
    public Color Outline => Pick(0xDCE2EF, 0x394760, 0xA7CED6);
    public Color FieldEdge => Pick(0x768199, 0x798EAE, 0x567B82);
}
