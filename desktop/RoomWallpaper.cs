using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SharedChat;

public partial class MainWindow
{
    private const string FollowChat = "inherit";
    private (string User, string Room)? wallpaperScope;
    private string personalWallpaper = FollowChat;
    private string? wallpaperPreview;
    private Action? restoreWallpaperPanel;

    // A filename never contains a server-provided path, account name or room name.
    // The local choice is separate from the shared, versioned room settings.
    private static string WallpaperPath((string User, string Room) scope)
    {
        byte[] key = Encoding.UTF8.GetBytes($"{scope.User.Length}:{scope.User}{scope.Room}");
        return Path.Combine(Path.GetDirectoryName(ClientSettings.FilePath)!, "backgrounds",
            Convert.ToHexString(SHA256.HashData(key)) + ".txt");
    }

    private static string ReadWallpaper(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length <= 64)
            {
                using var reader = new StreamReader(input);
                string key = reader.ReadToEnd();
                if (RoomArt.Keys.Contains(key) || RoomThemes().Any(t => "flat-" + t.Key == key)) return key;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return FollowChat;
    }

    private static void WriteWallpaper(string path, string key)
    {
        if (key == FollowChat)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, key);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private bool SwitchWallpaperScope()
    {
        (string User, string Room)? next = current is { IsVault: false } room ? (me.Id, room.Id) : null;
        if (wallpaperScope == next) return false;
        wallpaperScope = next;
        personalWallpaper = next is { } scope ? ReadWallpaper(WallpaperPath(scope)) : FollowChat;
        if (restoreWallpaperPanel != null) Dismiss();
        return true;
    }

    private Brush WallpaperBrush(string key)
    {
        if (key == FollowChat) key = roomSettings?.Theme ?? "default";
        if (key.StartsWith("flat-", StringComparison.Ordinal)) return RoomTint(key[5..]);
        return RoomArt.Keys.Contains(key) ? RoomArt.Create(key, DarkTheme) : Color("Canvas");
    }

    private void ApplyRoomTheme() =>
        ConversationSurface.Background = WallpaperBrush(wallpaperPreview ?? personalWallpaper);

    private void PreviewWallpaper(string? key)
    {
        wallpaperPreview = key;
        ApplyRoomTheme();
    }

    // Reuse the normal modal keyboard, focus and cancellation paths. Only shade
    // the left edge, so the real conversation remains visible at its true colours.
    private void ShowWallpaperPanel(bool shared)
    {
        var shade = Shade.Background;
        var padding = DialogCard.Padding;
        double maxHeight = PeopleScroll.MaxHeight;
        restoreWallpaperPanel = () =>
        {
            Shade.Background = shade;
            DialogCard.ClearValue(HorizontalAlignmentProperty);
            DialogCard.ClearValue(WidthProperty);
            DialogCard.ClearValue(Border.BorderBrushProperty);
            DialogCard.ClearValue(Border.BorderThicknessProperty);
            DialogCard.Padding = padding;
            PeopleScroll.MaxHeight = maxHeight;
        };
        double width = shared ? 402 : 346;
        var scrim = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(width - 10, 0), EndPoint = new Point(width + 38, 0)
        };
        scrim.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(120, 25, 28, 54), 0));
        scrim.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(0, 25, 28, 54), 1));
        Shade.Background = scrim;
        DialogCard.HorizontalAlignment = HorizontalAlignment.Left;
        DialogCard.Width = width;
        DialogCard.Padding = new Thickness(15);
        DialogCard.BorderBrush = Color("Outline");
        DialogCard.BorderThickness = new Thickness(1);
        PeopleScroll.MaxHeight = double.PositiveInfinity;
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        DialogBodyScroll.ScrollToTop();
    }

    private void EndWallpaperPreview()
    {
        if (restoreWallpaperPanel == null) return;
        restoreWallpaperPanel();
        restoreWallpaperPanel = null;
        PreviewWallpaper(null);
    }

    private void WallpaperClick(object sender, RoutedEventArgs e)
    {
        if (current?.IsVault != false || closed || working || Shade.Visibility == Visibility.Visible ||
            TutorialOpen || wallpaperScope is not { } scope) return;
        string choice = personalWallpaper;
        Action<string>? mark = null;
        Dialog(L.Pick("Фон для меня", "My background"),
            L.Pick("Выберите фон и посмотрите на беседу справа. «Сохранить» оставит его только для вас в этом чате на этом ПК.",
                "Choose a background to preview it on the right. Save applies it just for you in this chat on this PC."),
            L.Pick("Сохранить", "Save"), () =>
            {
                if (scope == wallpaperScope && choice != personalWallpaper)
                {
                    try { WriteWallpaper(WallpaperPath(scope), choice); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        choice = personalWallpaper;
                        mark!(choice);
                        PreviewWallpaper(null);
                        throw new ChatError(L.Pick("Не удалось сохранить фон на этом ПК. Проверьте доступ к папке настроек.",
                            "Could not save your background. Check access to the settings folder."));
                    }
                    personalWallpaper = choice;
                }
                Dismiss();
                return Task.CompletedTask;
            });
        mark = WallpaperChoices(People, shared: false, key => choice = key);
        mark(choice);
        ShowWallpaperPanel(shared: false);
    }

    private Action<string> WallpaperChoices(StackPanel panel, bool shared, Action<string> choose)
    {
        var choices = new List<(Button Button, Border Check)>();
        void Mark(string key)
        {
            foreach (var (button, check) in choices)
            {
                bool selected = (string)button.Tag == key;
                check.Visibility = Vis(selected);
                button.BorderBrush = Color(selected ? "Accent" : "Outline");
                button.Foreground = Color(selected ? "Accent" : "Ink");
                button.Background = Color(selected ? "Tint" : "Surface");
                AutomationProperties.SetItemStatus(button, selected ? L.Pick("Выбрано", "Selected") : "");
            }
        }

        void Add(Panel row, string key, string label, double height)
        {
            bool followsChat = key == FollowChat;
            var check = new Border
            {
                Width = 17, Height = 17, CornerRadius = new CornerRadius(9), Background = Color("Primary"),
                VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(2),
                Child = new TextBlock { Text = "✓", Foreground = Brushes.White, FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center }
            };
            var thumbnail = new Border
            {
                Height = height, CornerRadius = new CornerRadius(6), Background = WallpaperBrush(key), Child = check
            };
            var content = new DockPanel();
            if (followsChat) thumbnail.Width = 58;
            DockPanel.SetDock(thumbnail, followsChat ? Dock.Left : Dock.Top);
            content.Children.Add(thumbnail);
            content.Children.Add(new TextBlock
            {
                Text = label, FontSize = followsChat ? 14 : 12, TextAlignment = TextAlignment.Center,
                Margin = followsChat ? new Thickness(9, 0, 0, 0) : new Thickness(0, 2, 0, 0),
                HorizontalAlignment = followsChat ? HorizontalAlignment.Left : HorizontalAlignment.Center
            });
            var button = new Button
            {
                Tag = key, Content = content, Style = Look("Bare"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(2), BorderThickness = new Thickness(2), Margin = new Thickness(2)
            };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) =>
            {
                choose(key);
                Mark(key);
                PreviewWallpaper(key);
            };
            choices.Add((button, check));
            row.Children.Add(button);
        }

        if (shared)
        {
            var options = new UniformGrid { Columns = 5 };
            foreach (var (key, label) in RoomThemes()) Add(options, key, label, 40);
            panel.Children.Add(options);
        }
        else
        {
            Add(panel, FollowChat, L.Pick("Как в чате", "Use chat background"), 36);
            panel.Children.Add(RoomLabel(L.Pick("Рисунки", "Illustrations")));
            var pictures = new UniformGrid { Columns = 4 };
            foreach (var key in RoomArt.Keys) Add(pictures, key, RoomArt.Label(key), 44);
            panel.Children.Add(pictures);
            panel.Children.Add(RoomLabel(L.Pick("Однотонные", "Solid colours")));
            var colours = new UniformGrid { Columns = 5 };
            Add(colours, "flat-default", L.Pick("Базовый", "Default"), 28);
            Add(colours, "flat-ocean", L.Pick("Лёд", "Ice"), 28);
            Add(colours, "flat-forest", L.Pick("Мята", "Mint"), 28);
            Add(colours, "flat-sunset", L.Pick("Персик", "Peach"), 28);
            Add(colours, "flat-lavender", L.Pick("Сирень", "Lilac"), 28);
            panel.Children.Add(colours);
        }
        return Mark;
    }

#if SHARED_GPT_SMOKE
    private async Task CheckRoomWallpaper(Action<string> snapshot)
    {
        static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var node in Descendants(child)) yield return node;
            }
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Pick(string key) => Click(Descendants(People).OfType<Button>().Single(b => b.Tag as string == key));
        void Expect(string key)
        {
            if (ConversationSurface.Background != WallpaperBrush(key))
                throw new Exception($"Expected room background {key}");
        }

        var scope = wallpaperScope!.Value;
        var room = current!;
        var initial = roomSettings!;
        var shade = Shade.Background;
        var draft = Draft.Text;
        string path = WallpaperPath(scope);
        if (!Path.GetFullPath(path).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(path) || initial.Theme != "default" || room.OwnerId != me.Id)
            throw new Exception("Wallpaper checks require an isolated new chat and test profile");
        Draft.Text = "Unsaved wallpaper draft";
        Click(WallpaperButton);
        foreach (var key in RoomArt.Keys)
        {
            Pick(key);
            Expect(key);
            if (ConversationSurface.Background is not DrawingBrush { IsFrozen: true })
                throw new Exception("Expected a frozen vector scene");
        }
        Pick("flat-ocean");
        if (ConversationSurface.Background is not SolidColorBrush || File.Exists(path))
            throw new Exception("Solid wallpaper or preview write");
        Pick("forest");
        snapshot("wallpaper-personal");
        Click(Alternate);
        Expect("default");
        if (File.Exists(path) || shade != Shade.Background || !double.IsNaN(DialogCard.Width))
            throw new Exception("Wallpaper cancellation changed storage or dialog layout");

        preferences.Theme = AppTheme.Dark;
        ApplySettings();
        Click(WallpaperButton);
        Pick("aurora");
        Expect("aurora");
        snapshot("wallpaper-dark");
        await confirmAction!();
        if (ReadWallpaper(path) != "aurora" || ReadWallpaper(WallpaperPath(("other", room.Id))) != FollowChat)
            throw new Exception("Personal wallpaper not saved separately");
        preferences.Theme = AppTheme.Light;
        ApplySettings();
        Expect("aurora");
        Click(WallpaperButton);
        Pick("space");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { await confirmAction!(); throw new Exception("Locked wallpaper was replaced"); }
            catch (ChatError) { }
        }
        Expect("aurora");
        Pick("garden");
        current = room with { Id = "another-room" };
        ApplyRoomSettings(null);
        Expect("default");
        if (Shade.Visibility != Visibility.Collapsed) throw new Exception("Preview leaked to another room");
        current = room;
        ApplyRoomSettings(initial);
        Expect("aurora");

        EditRoom(room, initial);
        Pick("sunset");
        Expect("sunset");
        snapshot("wallpaper-shared");
        if ((await account!.Read(room.Id)).Settings?.Theme != initial.Theme)
            throw new Exception("Shared preview was sent before saving");
        Click(CloseShade);
        Expect("aurora");
        EditRoom(room, initial);
        Pick("ocean");
        var name = Descendants(People).OfType<TextBox>().First();
        name.Text = "";
        try { await confirmAction!(); throw new Exception("Invalid shared update saved"); }
        catch (ChatError) { }
        Expect("aurora");
        name.Text = room.Name;
        Pick("ocean");
        await confirmAction!();
        Expect("aurora");
        if ((await account.Read(room.Id)).Settings?.Theme != "ocean")
            throw new Exception("Shared wallpaper was not saved");
        Click(WallpaperButton);
        Pick(FollowChat);
        Expect("ocean");
        await confirmAction!();
        if (File.Exists(path)) throw new Exception("Personal choice not cleared");
        EditRoom(room, roomSettings!);
        Pick("default");
        await confirmAction!();
        Expect("default");
        if (Draft.Text != "Unsaved wallpaper draft" || Shade.Background != shade)
            throw new Exception("Wallpaper change affected draft or dialog");
        Draft.Text = draft;
        HideNotice(null, EventArgs.Empty);
        Console.WriteLine("OK WPF personal and shared wallpapers, live previews, dark mode, room isolation, lock, cancel, save and reset");
    }
#endif
}
