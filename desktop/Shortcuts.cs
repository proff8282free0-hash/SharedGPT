using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SharedChat;

internal enum ChatAction { Send, Paste, Tutorial, Settings, Voice, NewLine }

internal readonly record struct KeyChord(Key Code, ModifierKeys Modifiers)
{
    internal static KeyChord Read(KeyEventArgs e) =>
        new(e.Key == Key.System ? e.SystemKey : e.Key, e.KeyboardDevice.Modifiers);

    internal bool Allowed(ChatAction action)
    {
        if (Code == Key.Enter)
            return (action is ChatAction.Send or ChatAction.NewLine) &&
                (Modifiers & ~(ModifierKeys.Shift | ModifierKeys.Control)) == 0;
        if (Modifiers != ModifierKeys.None && Modifiers != ModifierKeys.Control &&
            Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return false;
        if (Code is >= Key.F1 and <= Key.F12) return Code != Key.F5;
        if (!Modifiers.HasFlag(ModifierKeys.Control)) return false;
        // Keep standard editing keys, AltGr, window navigation and plain typing available.
        if (Modifiers == ModifierKeys.Control && Code is Key.A or Key.C or Key.X or Key.Z or Key.Y) return false;
        if (Code == Key.V && Modifiers == ModifierKeys.Control) return action == ChatAction.Paste;
        return Code is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or Key.OemComma;
    }

    public override string ToString()
    {
        string key = Code switch
        {
            Key.Enter => "Enter",
            Key.OemComma => ",",
            >= Key.D0 and <= Key.D9 => ((int)Code - (int)Key.D0).ToString(),
            _ => Code.ToString()
        };
        return (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
               (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + key;
    }
}

internal sealed class ClientSettings
{
    public bool UseStandaloneCodex { get; set; }
    public string CodexCliPath { get; set; } = "";
    public string CodexCliSha256 { get; set; } = "";
    public AppTheme Theme { get; set; }
    public bool TranscribeVoice { get; set; } = true;
    public Dictionary<ChatAction, KeyChord> Shortcuts { get; init; } = new()
    {
        [ChatAction.Send] = new(Key.Enter, ModifierKeys.None),
        [ChatAction.NewLine] = new(Key.Enter, ModifierKeys.Shift),
        [ChatAction.Paste] = new(Key.V, ModifierKeys.Control),
        [ChatAction.Tutorial] = new(Key.F1, ModifierKeys.None),
        [ChatAction.Settings] = new(Key.OemComma, ModifierKeys.Control),
        [ChatAction.Voice] = new(Key.R, ModifierKeys.Control | ModifierKeys.Shift)
    };

    internal ClientSettings Copy() => new()
    {
        UseStandaloneCodex = UseStandaloneCodex, CodexCliPath = CodexCliPath, CodexCliSha256 = CodexCliSha256,
        Theme = Theme, TranscribeVoice = TranscribeVoice, Shortcuts = new(Shortcuts)
    };

    internal bool SwapComposerKeys(ChatAction action, ChatAction other)
    {
        if (action == other || action is not (ChatAction.Send or ChatAction.NewLine) ||
            other is not (ChatAction.Send or ChatAction.NewLine)) return false;
        (Shortcuts[action], Shortcuts[other]) = (Shortcuts[other], Shortcuts[action]);
        return true;
    }

    internal bool Valid()
    {
        var actions = Enum.GetValues<ChatAction>();
        return Enum.IsDefined(Theme) && Shortcuts != null && Shortcuts.Count == actions.Length &&
               actions.All(a => Shortcuts.TryGetValue(a, out var key) && key.Allowed(a)) &&
               Shortcuts.Values.Distinct().Count() == actions.Length;
    }

    internal void MigrateLegacyShortcuts()
    {
        // Legacy profiles could already use Shift+Enter for Send.
        // Preserve the five saved actions and choose an unoccupied Enter chord for NewLine.
        if (Shortcuts.ContainsKey(ChatAction.NewLine)) return;
        foreach (var modifiers in new[] { ModifierKeys.Shift, ModifierKeys.None, ModifierKeys.Control,
            ModifierKeys.Control | ModifierKeys.Shift })
        {
            var chord = new KeyChord(Key.Enter, modifiers);
            if (Shortcuts.ContainsValue(chord)) continue;
            Shortcuts.Add(ChatAction.NewLine, chord);
            return;
        }
    }

#if SHARED_GPT_SMOKE
    internal static string FilePath => Path.Combine(AppContext.BaseDirectory, "smoke-settings", "preferences.json");
#else
    internal static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharedGPTChat", "preferences.json");
#endif
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    internal static ClientSettings Load()
    {
        try
        {
            using var input = File.OpenRead(FilePath);
            if (input.Length <= 16384 && JsonSerializer.Deserialize<ClientSettings>(input, Json) is { Shortcuts: not null } stored)
            {
                // Older profiles only store the original five actions. Preserve their theme and custom keys.
                stored.MigrateLegacyShortcuts();
                // Invalid pins must require a new check, never an implicit switch to Store.
                stored.CodexCliSha256 ??= "";
                if (stored.CodexCliPath == null) stored.CodexCliSha256 = stored.CodexCliPath = "";
                if (stored.Valid()) return stored;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal void Save()
    {
        if (!Valid()) throw new InvalidDataException();
        string file = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                JsonSerializer.Serialize(stream, this, Json);
                if (stream.Length > 16384) throw new InvalidDataException();
            }
            File.Move(temporary, file, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}

public partial class MainWindow
{
    private ClientSettings preferences = ClientSettings.Load();
    private bool DarkTheme => preferences.Theme == AppTheme.Dark;
    private bool TranscribeVoice => preferences.TranscribeVoice;
    private string ShortcutText(ChatAction action) => preferences.Shortcuts[action].ToString();
    private bool MatchesShortcut(ChatAction action, KeyEventArgs e) =>
        !TutorialOpen && !Shade.IsVisible && preferences.Shortcuts[action] == KeyChord.Read(e);

    private void InitializeSettings()
    {
        ApplySettings();
        PreviewKeyDown += OnShortcut;
    }

    private void ApplySettings()
    {
        ((ThemePalette)FindResource("ThemeColors")).Apply(preferences.Theme);
        ApplyRoomTheme();
        RefreshShortcutLabels();
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        if (e.Handled || closed || working || transfer != null || classicJob != null ||
            TutorialOpen || Shade.IsVisible) return;
        // DraftKey owns Send, NewLine and Paste, so these shortcuts never act on login codes or other fields.
        if (MatchesShortcut(ChatAction.Settings, e))
        {
            e.Handled = true;
            if (!e.IsRepeat) OnSettings(this, e);
        }
        else if (MatchesShortcut(ChatAction.Tutorial, e))
        {
            e.Handled = true;
            if (!e.IsRepeat) OnTutorial(this, e);
        }
        else if (MatchesShortcut(ChatAction.Voice, e) && VoiceButton.IsVisible && VoiceButton.IsEnabled)
        {
            e.Handled = true;
            if (!e.IsRepeat) VoiceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }
}
