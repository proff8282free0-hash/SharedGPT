using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SharedChat;

public partial class MainWindow
{
    private static string DuoPrivacy => L.Pick("Уберите пароли, ключи доступа и персональные данные.",
        "Remove passwords, access keys and personal information.");

    private void ShowDuoNote(Person target, Func<string, Task> submit)
    {
        if (closed || TutorialOpen || account == null || current?.IsVault != false) return;
        if (string.IsNullOrWhiteSpace(target.Id) || target.Id.Any(char.IsWhiteSpace) || target.Id == me.Id ||
            target.Id.Equals("@all", StringComparison.OrdinalIgnoreCase) || !members.Contains(target))
        {
            ShowNotice(AgentContextChanged().Message);
            return;
        }
        var client = account;
        string roomId = current.Id, userId = me.Id;
        var input = new TextBox
        {
            MaxLength = DuoProtocol.NoteLimit, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 110, MaxHeight = 176
        };
        string consent = L.Pick(
            $"Разрешаю отправить этот текст лично участнику «{AgentName(target)}» и передать его обоим помощникам Codex.",
            $"Send this text privately to {AgentName(target)} and share it with both Codex assistants.");
        var approve = new CheckBox
        {
            Content = new TextBlock { Text = consent, Foreground = Color("Ink"), TextWrapping = TextWrapping.Wrap },
            IsChecked = false, Margin = new Thickness(0, 12, 0, 2), ToolTip = target.Id
        };
        AutomationProperties.SetName(approve, consent);
        bool CurrentPanel() => !closed && account == client && me?.Id == userId &&
            current is { IsVault: false } && current.Id == roomId && members.Contains(target) && People.Children.Contains(approve);
        string Note() => input.Text.Replace("\r\n", "\n");
        bool Valid() => input.Text.Length <= input.MaxLength && DuoProtocol.IsNote(Note());
        async Task Submit()
        {
            if (!CurrentPanel() || roomSettings?.Permissions is not { Ai: true, Direct: true }) throw AgentContextChanged();
            if (!Valid() || approve.IsChecked != true)
                throw new ChatError(L.Pick("Проверьте уточнение и подтвердите отправку.", "Review the clarification and confirm sharing."));
            string text = Note();
            approve.IsChecked = false;
            await submit(text);
            if (People.Children.Contains(approve)) Dismiss();
        }

        Dialog(L.Pick("Уточнить задачу", "Clarify the task"),
            L.Pick($"Чат «{current.Name}». Уточнение попадёт в запросы, отправленные после его получения. Уже начатый ответ не изменится.",
                $"Chat “{current.Name}”. Requests sent after the clarification arrives will include it. Replies already in progress won’t change."),
            L.Pick("Отправить уточнение", "Send clarification"), Submit);
        confirmError = "task.execute-error";
        var width = DialogCard.MaxWidth;
        var height = PeopleScroll.MaxHeight;
        resetTaskPanel = () =>
        {
            DialogCard.MaxWidth = width;
            PeopleScroll.MaxHeight = height;
            Confirm.ClearValue(IsEnabledProperty);
        };
        DialogCard.MaxWidth = 594;
        PeopleScroll.MaxHeight = double.PositiveInfinity;
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        DialogBodyScroll.ScrollToTop();
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var count = new TextBlock { Foreground = Color("Muted"), FontSize = 13 };
        DockPanel.SetDock(count, Dock.Right);
        heading.Children.Add(count);
        heading.Children.Add(DuoFileButton(input));
        People.Children.Add(heading);
        AutomationProperties.SetName(input, L.Pick("Текст уточнения", "Clarification"));
        People.Children.Add(new Border
        {
            Style = Look("Round"), Child = input, Background = Color("Canvas"), Margin = new Thickness(0, 0, 0, 10)
        });
        var invalid = new TextBlock
        {
            Foreground = Color("Accent"), FontSize = 14, Margin = new Thickness(0, 0, 0, 6),
            Text = L.Pick("Проверьте длину текста. Уберите служебные метки, табуляцию и скрытые символы.",
                "Check the length and remove control markers, tabs and hidden characters.")
        };
        People.Children.Add(invalid);
        People.Children.Add(new TextBlock { Text = DuoPrivacy, Foreground = Color("Accent"), FontWeight = FontWeights.SemiBold });
        People.Children.Add(approve);

        void Update()
        {
            if (!People.Children.Contains(approve)) return;
            int n = DuoProtocol.Count(Note()), remaining = Math.Max(0, input.MaxLength - input.Text.Length);
            count.Text = n == input.Text.Length ? $"{n} / {input.MaxLength}" :
                L.Pick($"{n} знаков · осталось {remaining} ед.", $"{n} chars · {remaining} units left");
            bool valid = Valid();
            invalid.Visibility = Vis(!valid && !string.IsNullOrWhiteSpace(input.Text));
            approve.IsEnabled = CurrentPanel() && valid;
            Confirm.IsEnabled = approve.IsEnabled && approve.IsChecked == true;
        }
        input.TextChanged += (_, _) => { approve.IsChecked = false; Update(); };
        approve.Checked += (_, _) => Update();
        approve.Unchecked += (_, _) => Update();
        Update();
        input.Focus();
    }

    private Button DuoFileButton(TextBox destination)
    {
        var button = new Button
        {
            Content = L.Pick("Из файла…", "From file…"), Style = Look("Soft"), HorizontalAlignment = HorizontalAlignment.Left,
            MinHeight = 30, Padding = new Thickness(10, 4, 10, 4), FontSize = 13,
            ToolTip = L.Pick("Вставить выделенный текст из локального файла UTF-8 до 32 КиБ.",
                "Insert selected text from a local UTF-8 file up to 32 KiB.")
        };
        AutomationProperties.SetName(button, L.Pick("Вставить фрагмент из файла", "Insert text from a file"));
        bool CurrentEditor() => !closed && !working && destination.IsEnabled && !destination.IsReadOnly &&
            destination.MaxLength > 0 && People.IsAncestorOf(destination);
        button.Click += (_, _) =>
        {
            if (!CurrentEditor()) return;
            var picker = new OpenFileDialog
            {
                Title = L.Pick("Локальный файл UTF-8 до 32 КиБ", "Local UTF-8 file up to 32 KiB"),
                Filter = L.Pick("Текст и настройки", "Text and settings") + "|" + DuoTextFile.Patterns,
                CheckFileExists = true, CheckPathExists = true, DereferenceLinks = false, AddExtension = false,
                Multiselect = false, RestoreDirectory = true, ValidateNames = true
            };
            try
            {
                if (picker.ShowDialog(this) != true || !CurrentEditor()) return;
                string text = DuoTextFile.Read(picker.FileName);
                var fragment = SelectDuoFragment(text, DuoSpace(destination));
                if (CurrentEditor() && fragment != null) InsertDuoFragment(destination, fragment);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                ArgumentException or NotSupportedException or COMException or System.Security.SecurityException)
            {
                ShowNotice(L.Pick("Выберите обычный локальный текстовый файл UTF-8 до 32 КиБ без скрытых символов.",
                    "Choose a regular local UTF-8 text file up to 32 KiB without hidden characters."));
            }
        };
        return button;
    }

    private static int DuoSpace(TextBox box) => Math.Max(0, box.MaxLength - box.Text.Length + box.SelectionLength);
    private static bool DuoFits(string text, int space) => text.Length <= space && DuoProtocol.IsNote(text.Replace("\r\n", "\n"));

    private static void InsertDuoFragment(TextBox box, string fragment)
    {
        if (box.IsReadOnly || !DuoFits(fragment, DuoSpace(box))) return;
        box.SelectedText = fragment;
        box.Focus();
    }

    private string? SelectDuoFragment(string text, int space)
    {
        var panel = new DockPanel { Margin = new Thickness(18) };
        var window = new Window
        {
            Owner = this, Title = L.Pick("Выбор фрагмента", "Select an excerpt"), ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 654, Height = 470, MinWidth = 440,
            MinHeight = 330, Foreground = Color("Ink"), Background = Color("Surface"), FontSize = 15, Content = panel
        };
        var help = new TextBlock
        {
            Text = L.Pick("Выделите нужный текст. Перед отправкой его можно будет изменить. Файл и путь останутся на компьютере.",
                "Select the text you need. You can edit it before sending. The file and its path stay on this computer."),
            Margin = new Thickness(0, 0, 0, 6)
        };
        DockPanel.SetDock(help, Dock.Top);
        panel.Children.Add(help);
        var warning = new TextBlock
        {
            Text = DuoPrivacy, FontWeight = FontWeights.SemiBold, Foreground = Color("Accent"), Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(warning, Dock.Top);
        panel.Children.Add(warning);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        var insert = new Button { Content = L.Pick("Вставить", "Insert"), IsEnabled = false };
        var cancel = new Button { Content = L.Pick("Отмена", "Cancel"), IsCancel = true, Style = Look("Soft"), Margin = new Thickness(6, 0, 8, 0) };
        foreach (var b in new[] { insert, cancel }) { DockPanel.SetDock(b, Dock.Right); footer.Children.Add(b); }
        var status = new TextBlock { FontSize = 13, Foreground = Color("Muted") };
        footer.Children.Add(status);
        var view = new TextBox
        {
            IsReadOnly = true, IsUndoEnabled = false, IsReadOnlyCaretVisible = true,
            IsInactiveSelectionHighlightEnabled = true, Text = text,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"), VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(view, window.Title);
        panel.Children.Add(new Border { Style = Look("Round"), Background = Color("Canvas"), Child = view });
        void Update()
        {
            insert.IsEnabled = DuoFits(view.SelectedText, space);
            bool invalid = view.SelectionLength > 0 && !insert.IsEnabled;
            status.Text = invalid && view.SelectionLength <= space
                ? L.Pick("Выделите текст без служебных меток.", "Select text without control markers.")
                : L.Pick($"Выделено {view.SelectionLength} из {space} доступных",
                    $"Selected {view.SelectionLength} of {space} available");
            status.Foreground = Color(invalid ? "Accent" : "Muted");
        }
        string? chosen = null;
        view.SelectionChanged += (_, _) => Update();
        window.Loaded += (_, _) => { view.Focus(); view.Select(0, 0); };
        insert.Click += (_, _) =>
        {
            if (!DuoFits(view.SelectedText, space)) return;
            chosen = view.SelectedText;
            window.DialogResult = true;
        };
        Update();
        return window.ShowDialog() == true ? chosen : null;
    }

    private static class DuoTextFile
    {
        internal const string Patterns = "*.txt;*.md;*.json;*.ini;*.yaml;*.yml;*.csv;*.log;*.toml";
        private const int MaxBytes = 32 * 1024;
        private const FileAttributes Unsafe = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint |
            FileAttributes.Device | FileAttributes.Offline;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);
        [DllImport("kernel32.dll")]
        private static extern uint GetFileType(SafeFileHandle file);
        [DllImport("kernel32.dll")]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoData data);
        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfoData
        {
            public FileAttributes Attributes;
            public uint CreatedLo, CreatedHi, AccessLo, AccessHi, WrittenLo, WrittenHi, Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo;
        }

        internal static bool ValidName(string path) =>
            Regex.IsMatch(path, @"\A[A-Za-z]:\\[^:/*?""<>|\p{Cc}\p{Cf}]+\z") &&
            Patterns.Split(';').Contains("*" + Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) &&
            path[3..].Split('\\').All(name => name.Length > 0 && name[^1] is not (' ' or '.') &&
                !Regex.IsMatch(name, @"^(CON(IN\$|OUT\$)?|PRN|AUX|NUL|CLOCK\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) &&
            path.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

        internal static string Read(string path)
        {
            if (!ValidName(path) || new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw new InvalidDataException();
            // Check each component in order without enumerating any directory.
            string current = path[..3];
            foreach (string part in path[3..].Split('\\'))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & Unsafe) != 0) throw new InvalidDataException();
            }
            // Read only from this locked handle after checking its final path, attributes and size.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var actual = new StringBuilder(32768);
            var handle = stream.SafeFileHandle;
            uint length = GetFinalPathNameByHandle(handle, actual, (uint)actual.Capacity, 0);
            if (length == 0 || length >= actual.Capacity || !actual.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase) ||
                GetFileType(handle) != 1 || !GetFileInformationByHandle(handle, out var info) || info.Links != 1 ||
                (info.Attributes & (Unsafe | FileAttributes.Directory)) != 0 || info.SizeHi != 0 || info.SizeLo is < 1 or > MaxBytes)
                throw new InvalidDataException();
            var data = new byte[info.SizeLo];
            stream.ReadExactly(data);
            return Decode(data);
        }

        internal static string Decode(byte[] data)
        {
            if (data.Length is < 1 or > MaxBytes) throw new InvalidDataException();
            int start = data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
            string text = new UTF8Encoding(false, true).GetString(data, start, data.Length - start)
                .Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
            if (string.IsNullOrWhiteSpace(text) || text.EnumerateRunes().Any(r => r.Value != '\n' &&
                Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)) throw new InvalidDataException();
            return text.Replace("\n", "\r\n");
        }
    }

#if SHARED_GPT_SMOKE
    private void CheckDuoNote(Action<string> snapshot)
    {
        if (account == null || current?.IsVault != false || Shade.Visibility == Visibility.Visible || working)
            throw new Exception("Duo clarification requires an active chat");
        var partner = members.First(x => x.Id != me.Id);
        var original = (Draft.Text, selected, attachment, retry, current, account);
        var before = messages.ToArray();
        var dimensions = (DialogCard.MaxWidth, PeopleScroll.MaxHeight);
        if (!DuoTextFile.ValidName(@"C:\notes\test.JSON") ||
            new[] { @"\\host\file.txt", @"C:\file.cmd", @"C:\x:stream.log", @"C:\CON.md", @"C:\a\..\b.txt" }.Any(DuoTextFile.ValidName))
            throw new Exception("Duo local path policies");
        var limit = new string('x', 32768);
        if (DuoTextFile.Decode(Encoding.UTF8.GetBytes(limit)) != limit) throw new Exception("Duo 32 KiB preview");
        foreach (byte[] bad in new byte[][] { [], [0xc0, 0x80], [65, 0], Encoding.UTF8.GetBytes(limit + "x"), Encoding.UTF8.GetBytes("a\u202eb") })
        {
            try { DuoTextFile.Decode(bad); }
            catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException) { continue; }
            throw new Exception("Duo accepted invalid file content");
        }
        string sample = DuoTextFile.Decode(Encoding.UTF8.GetBytes("\ufeffmode = local\n\toption = 3"));
        if (sample != "mode = local\r\n    option = 3") throw new Exception("Duo UTF-8 preview");
        ShowDuoNote(partner, _ => throw new Exception("Duo smoke must never submit"));
        var input = People.Children.OfType<Border>().Select(b => b.Child).OfType<TextBox>().Single();
        var approve = People.Children.OfType<CheckBox>().Single();
        if (input.Text.Length != 0 || input.MaxLength != DuoProtocol.NoteLimit || approve.IsChecked != false ||
            Confirm.IsEnabled || !AutomationProperties.GetName(approve).Contains(AgentName(partner)))
            throw new Exception("Duo initial clarification or recipient");
        foreach (string bad in new[] { " ", "[SharedGPT:Codex] nested", "a\u200bb", new string('x', input.MaxLength + 1) })
        {
            input.Text = bad;
            if (approve.IsEnabled || Confirm.IsEnabled) throw new Exception("Duo invalid clarification accepted");
        }
        input.Text = new string('x', input.MaxLength);
        approve.IsChecked = true;
        InsertDuoFragment(input, sample);
        if (!Confirm.IsEnabled || input.Text.Contains("mode")) throw new Exception("Duo exceeded input capacity");
        input.SelectAll();
        InsertDuoFragment(input, sample);
        if (input.Text != sample || approve.IsChecked != false || Confirm.IsEnabled) throw new Exception("Duo insertion retained consent");
        input.Text = L.Pick("Сохраните текущие настройки при обновлении.\n", "Keep the current settings when updating.\n") + sample;
        approve.IsChecked = true;
        if (!Confirm.IsEnabled) throw new Exception("Duo valid clarification disabled");
        snapshot(L.English ? "duo-note-en" : "duo-note");
        input.Text += "!";
        if (approve.IsChecked != false || Confirm.IsEnabled) throw new Exception("Duo edit retained consent");
        Alternate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Shade.Visibility != Visibility.Collapsed || confirmAction != null || resetTaskPanel != null ||
            original != (Draft.Text, selected, attachment, retry, current, account) || !messages.SequenceEqual(before) ||
            dimensions != (DialogCard.MaxWidth, PeopleScroll.MaxHeight)) throw new Exception("Duo clarification cancel changed chat");
        Console.WriteLine("OK Duo clarification " + (L.English ? "EN" : "RU") + ", consent, local text, limits, draft unchanged");
    }
#endif
}
