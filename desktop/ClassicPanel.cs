using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UIA = System.Windows.Automation;

namespace SharedChat;

// The Windows companion is independent of the cloud plugin and the Codex profile.
// One visible request binds an exact prompt to a private recipient. No keyboard hooks.
internal static partial class ClassicWindows
{
    internal const string Family = "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0";
    private delegate bool WindowCallback(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint rights, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(IntPtr process, ref uint length, StringBuilder name);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetStyle(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetStyle(IntPtr hwnd, int index, IntPtr value);

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string args,
            uint options, out uint pid);
    }

    internal static void KeepSelection(IntPtr hwnd)
    {
        // The small panel must not take keyboard focus away from the Classic document on click.
        const int exStyle = -20;
        SetStyle(hwnd, exStyle, (IntPtr)(GetStyle(hwnd, exStyle).ToInt64() | 0x08000000L));
    }

    internal static bool IsClassic(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        var proc = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (proc == IntPtr.Zero) return false;
        try
        {
            uint length = 256;
            var family = new StringBuilder((int)length);
            return GetPackageFamilyName(proc, ref length, family) == 0 &&
                string.Equals(Family, family.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(proc); }
    }

    internal static IntPtr Find()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((window, _) => {
            if (!IsClassic(window)) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    internal static async Task<IntPtr> Activate()
    {
        var window = Find();
        if (window == IntPtr.Zero)
        {
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"), true)!;
                var manager = (IApplicationActivationManager)Activator.CreateInstance(type)!;
                try { manager.ActivateApplication(Family + "!ChatGPT", "", 0, out _); }
                finally { Marshal.ReleaseComObject(manager); }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or TypeLoadException)
            {
                throw new ChatError(L.Pick("Установите ChatGPT Classic для Windows из Microsoft Store и откройте его.","Install ChatGPT Classic for Windows from Microsoft Store and open it."));
            }
            for (int n = 0; n < 40 && window == IntPtr.Zero; n++)
            {
                await Task.Delay(250);
                window = Find();
            }
        }
        if (!IsClassic(window)) throw new ChatError(L.Pick("Не удалось открыть ChatGPT Classic. Запустите его и повторите.","Could not open ChatGPT Classic. Start it and try again."));
        if (IsIconic(window)) ShowWindowAsync(window, 9);
        SetForegroundWindow(window);
        return window;
    }

}

public partial class MainWindow
{
    private Window? classicPanel;
    private IntPtr classicWindow;
    private TextBlock? classicRoom;
    private TextBlock? classicHint;
    private Button? classicSend, classicPick;
    private ComboBox? classicPeople;
    private CheckBox? classicAsFile, classicAutomatic;
    private TextBlock? classicTo, classicExample;
    private StackPanel? classicControls;
    private LocalFile? classicAttachment;
    private DispatcherTimer? classicWatch;
    private CancellationTokenSource? classicJob;
    private string? panelRoom;
    private string Instructions => commandMode ? CommandHint : L.Pick("Наберите запрос в Classic. До нажатия Enter разрешите отправку одного ответа.","Type your prompt in Classic. Allow sending one reply before you press Enter.");
    private sealed record Target(string Id, string Label);

    private async Task ToggleClassic()
    {
        if (classicPanel != null)
        {
            DisconnectClassic();
            Dismiss();
            ShowNotice(L.Pick("Панель Classic отключена.","Classic disconnected."));
            return;
        }
        await EnableClassic(true);
    }

    private async Task EnableClassic(bool commands=false)
    {
        var saved = account;
        if (saved == null || closed) return;
        if (classicJob != null) throw new ChatError(L.Pick("Дождитесь отправки из Classic или отмените её.","Wait for delivery or cancel the current request."));
        var window = await ClassicWindows.Activate();
        if (closed || saved != account) return;
        Dismiss();
        classicWindow = window;
        if (classicPanel == null) BuildClassicPanel(commands);
        RefreshClassic();
        if (classicPanel!.WindowState == WindowState.Minimized) classicPanel.WindowState = WindowState.Normal;
        classicPanel.Show();
        UpdatePanelVisibility();
        ShowNotice(L.Pick("Панель подключена. Перейдите в ChatGPT Classic.","Connected. Switch to ChatGPT Classic."));
    }

    private void DisconnectClassic()
    {
        classicWatch?.Stop();
        classicWatch = null;
        var panel = classicPanel;
        classicPanel = null;
        classicRoom = classicHint = null;
        CancelCommands();
        classicJob = null;
        classicAutomatic=null;
        classicTo=classicExample=null;
        panelRoom = null;
        classicSend = classicPick = null;
        classicControls = null;
        classicPeople = null;
        classicAsFile = null;
        classicAttachment = null;
        classicWindow = IntPtr.Zero;
        panel?.Close();
    }

    private void RefreshClassic()
    {
        if (classicRoom == null || classicHint == null || classicPeople == null || classicControls == null) return;
        bool same = panelRoom == current?.Id;
        if (!same) {
            ClearIntent();
            classicJob?.Cancel();
            classicAttachment = null;
            classicAsFile!.IsChecked = false;
        }
        panelRoom = current?.Id;
        string? to = same && classicPeople.SelectedItem is Target chosen ? chosen.Id : selected?.Id;
        var choices = members.Where(m => m.Id != me.Id).Select(m => new Target(m.Id, Display(m))).ToList();
        bool available = current?.IsVault == false && choices.Count != 0;
        var next = choices.Find(m => m.Id == to);
        if (!available || !commandMode && next == null) CancelCommands();
        classicRoom.Text = current?.Name ?? L.Pick("Выберите чат","Choose a chat");
        classicRoom.ToolTip = classicRoom.Text;
        classicControls.Visibility = Vis(available);
        classicPeople.ItemsSource = choices;
        classicPeople.SelectedItem = next;
        if (classicJob == null || !available)
            classicHint.Text = available ? Instructions :
                current?.IsVault == false ? L.Pick("Пригласите участника в этот чат, чтобы отправить ему ответ лично.","Invite someone to this chat to send a private message.")
                : L.Pick("Откройте общий чат с участниками или войдите по коду.","Open a shared chat with other members or join using a code.");
        ShowClassicOptions();
    }

    private void ShowClassicOptions()
    {
        if (classicPick == null || classicSend == null || classicPeople == null || classicAsFile == null) return;
        bool busy = classicJob != null;
        classicAutomatic!.IsEnabled=!busy;
        classicSend.Visibility=Vis(!commandMode || busy);
        classicTo!.Visibility=classicPeople.Visibility=classicAsFile.Visibility=Vis(!commandMode);
        classicExample!.Visibility=Vis(commandMode);
        classicSend.Content = busy ? L.Pick("Отменить","Cancel") : L.Pick("Отправить следующий ответ","Send next reply");
        classicSend.Style = busy ? Look("Soft") : (Style)FindResource(typeof(Button));
        classicSend.IsEnabled = busy || classicPeople.SelectedItem is Target;
        classicPeople.IsEnabled = !busy;
        classicAsFile.IsEnabled = !busy && classicAttachment == null;
        classicPick.IsEnabled = !busy && classicAsFile.IsChecked != true;
        classicPick.Content = classicAttachment == null ? L.Pick("＋ Указать файл до 4 ГиБ","＋ Choose file up to 4 GiB") :
            L.Pick("Убрать  ·  ","Remove  ·  ") + Short(classicAttachment.Name, 20) + "  ·  " + Bytes(classicAttachment.Size);
        classicPick.ToolTip = classicAttachment?.FullPath ?? L.Pick("Использовать этот файл для следующей команды отправки файла","Use this file for the next file command");
    }

    private void UpdatePanelVisibility()
    {
        if (classicPanel == null) return;
        var focused = ClassicWindows.GetForegroundWindow();
        if (!ClassicWindows.IsClassic(classicWindow)) { DisconnectClassic(); return; }
        // Never block unrelated apps. Keep the companion available on the taskbar.
        bool onTop = focused == classicWindow || focused == new WindowInteropHelper(classicPanel).Handle;
        if (classicPanel.Topmost != onTop) classicPanel.Topmost = onTop;
    }

    private async void ReturnToChat()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        if (current != null) { Draft.Focus(); await Poll(); }
    }

    private void BuildClassicPanel(bool commands)
    {
        var area = SystemParameters.WorkArea;
        var panel = new Window
        {
            Title = L.Pick("Общий чат GPT · Classic","Shared GPT Chat · Classic"), ShowActivated = false, ShowInTaskbar = true, Topmost = true,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.CanMinimize, AllowsTransparency = true,
            Background = Brushes.Transparent, Width = 364, SizeToContent = SizeToContent.Height,
            FontFamily = FontFamily, FontSize = 14, Foreground = Color("Ink"),
            Left = Math.Max(area.Left, area.Right - 386), Top = area.Top + 85
        };
        classicPanel = panel;
        panel.SourceInitialized += (_, _) => ClassicWindows.KeepSelection(new WindowInteropHelper(panel).Handle);
        panel.Closed += (_, _) =>
        {
            if (ReferenceEquals(classicPanel, panel)) { classicPanel = null; DisconnectClassic(); }
        };
        var body = new StackPanel();
        panel.Content = new Border
        {
            Background = Color("Surface"), BorderBrush = Color("Accent"), BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 8, 14, 14), Child = body
        };
        var top = new DockPanel();
        var close = new Button { Content = "×", FontSize = 18, ToolTip = L.Pick("Отключить Classic","Disconnect Classic"), Style = Look("Bare") };
        UIA.AutomationProperties.SetName(close, L.Pick("Отключить Classic","Disconnect Classic"));
        close.Click += (_, _) => DisconnectClassic();
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        var minimize = new Button { Content = "−", FontSize = 17, ToolTip = L.Pick("Свернуть панель","Minimize panel"), Style = Look("Bare") };
        UIA.AutomationProperties.SetName(minimize, L.Pick("Свернуть панель","Minimize panel"));
        minimize.Click += (_, _) => panel.WindowState = WindowState.Minimized;
        DockPanel.SetDock(minimize, Dock.Right);
        top.Children.Add(minimize);
        var name = new TextBlock { Text = L.Pick("Общий чат GPT   ·   Classic","Shared GPT Chat   ·   Classic"), Foreground = Color("Accent"), FontSize = 13, FontWeight = FontWeights.SemiBold, Cursor = Cursors.SizeAll };
        name.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) panel.DragMove(); };
        top.Children.Add(name);
        body.Children.Add(top);
        classicRoom = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        body.Children.Add(classicRoom);
        classicHint = new TextBlock { Style = Look("Small"), Margin = new Thickness(0, 5, 0, 10) };
        body.Children.Add(classicHint);
        classicControls = new StackPanel();
        body.Children.Add(classicControls);
        classicAutomatic=new CheckBox { Content=L.Pick("Команды в Classic","Commands in Classic"), IsChecked=commands,
            Margin=new Thickness(0,4,0,10),FontWeight=FontWeights.SemiBold };
        classicAutomatic.ToolTip=L.Pick("Программа распознаёт команды в активном окне и отправляет их без дополнительного подтверждения.",
            "The app recognizes commands in the active window and sends them without another confirmation.");
        classicAutomatic.Click+=(_,_)=>{
            ClearIntent();
            classicAsFile!.IsChecked=false;
            classicAttachment=null;
            classicHint!.Text=Instructions;
            ShowClassicOptions();
        };
        classicControls.Children.Add(classicAutomatic);
        classicExample=new TextBlock { Style=Look("Small"), Margin=new Thickness(0,0,0,10),
            Text=L.Pick("Можно указать имя файла или выбрать его ниже. Команды видит программа, доставку проверяйте здесь.",
            "Name a file or choose one below. This panel reads your commands and shows delivery status.") };
        classicControls.Children.Add(classicExample);
        classicTo=new TextBlock { Text=L.Pick("Кому лично","Private recipient"), FontWeight=FontWeights.SemiBold };
        classicControls.Children.Add(classicTo);
        classicPeople = new ComboBox { MinHeight=34, Padding=new Thickness(9,5,8,5), Margin=new Thickness(0,5,0,9), DisplayMemberPath="Label" };
        UIA.AutomationProperties.SetName(classicPeople, L.Pick("Получатель личного сообщения","Private message recipient"));
        classicPeople.SelectionChanged += (_,_) => {
            if (classicPeople?.SelectedItem is Target chosen)
            {
                classicPeople.ToolTip = chosen.Label + " · " + chosen.Id;
                if (classicJob == null && classicHint != null) classicHint.Text = Instructions;
            }
            ShowClassicOptions();
        };
        classicControls.Children.Add(classicPeople);
        classicPick = new Button { Style=Look("Soft"), Padding=new Thickness(6,5,6,5) };
        classicPick.Click += (_,_) => PickClassicFile();
        classicControls.Children.Add(classicPick);
        classicAsFile = new CheckBox { Content=L.Pick("Отправить ответ файлом .txt","Send the answer as a .txt file"), Margin=new Thickness(1,11,0,13) };
        classicAsFile.Checked += (_,_) => ShowClassicOptions();
        classicAsFile.Unchecked += (_,_) => ShowClassicOptions();
        classicControls.Children.Add(classicAsFile);
        classicSend = new Button();
        classicSend.Click += async (_,_) => await SendClassicOnce();
        classicControls.Children.Add(classicSend);
        var back = new Button { Content = L.Pick("Открыть общий чат","Open shared chat"), Style = Look("Bare"), Margin=new Thickness(0,6,0,0) };
        back.Click += (_,_) => ReturnToChat();
        body.Children.Add(back);
        classicWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        classicWatch.Tick += async (_, _) => {
            UpdatePanelVisibility();
            await ObserveClassic();
        };
        classicWatch.Start();
    }

    private void PickClassicFile()
    {
        if (classicPanel == null || classicJob != null || classicHint == null) return;
        ClearIntent();
        if (classicAttachment != null) { classicHint.Text=Instructions; classicAttachment = null; ShowClassicOptions(); return; }
        var picker = new Microsoft.Win32.OpenFileDialog { Title=L.Pick("Добавить к ответу Classic","Choose a file for Classic"), CheckFileExists = true };
        var panel = classicPanel;
        var room = panelRoom;
        try
        {
            if (picker.ShowDialog(panel) != true || panel != classicPanel || panelRoom != room) return;
            classicAttachment = new LocalFile(picker.FileName);
            ClearIntent();
            classicHint.Text = Instructions;
            ShowClassicOptions();
        }
        catch (Exception ex) { classicHint.Text = ex is ChatError ? ex.Message : L.Pick("Не удалось открыть выбранный файл.","Could not open the selected file."); }
    }

    private void AttachClassicMenu(TextBox text)
    {
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = L.Pick("Копировать","Copy"), Command = ApplicationCommands.Copy, CommandTarget = text };
        var all = new MenuItem { Header = L.Pick("Выделить всё","Select all"), Command = ApplicationCommands.SelectAll, CommandTarget = text };
        var share = new MenuItem { Header = L.Pick("Скопировать и открыть Classic","Copy and open Classic") };
        menu.Opened += (_, _) => share.Header = text.SelectionLength > 0
            ? L.Pick("Скопировать выделение и открыть Classic","Copy selection and open Classic") : L.Pick("Скопировать сообщение и открыть Classic","Copy message and open Classic");
        share.Click += async (_, _) => await Run(async () =>
        {
            var value = text.SelectionLength > 0 ? text.SelectedText : text.Text;
            if (account == null || current == null || string.IsNullOrWhiteSpace(value)) return;
            if (classicJob != null) throw new ChatError(L.Pick("Дождитесь отправки из Classic или отмените её.","Wait for delivery or cancel the current request."));
            // A pasted message from another person must never arm an automatic command.
            if (classicAutomatic != null)
            {
                classicAutomatic.IsChecked = false;
                ClearIntent();
                classicAttachment = null;
                classicAsFile!.IsChecked = false;
                if (classicHint != null) classicHint.Text = Instructions;
                ShowClassicOptions();
            }
            Clipboard.SetText(value);
            await EnableClassic();
            if (classicHint != null) classicHint.Text = L.Pick("Команды отключены. Вставьте сообщение в Classic клавишами Ctrl + V и добавьте вопрос.","Commands paused. Paste in Classic with Ctrl + V and add your question.");
        });
        menu.Items.Add(copy);
        menu.Items.Add(all);
        menu.Items.Add(new Separator());
        menu.Items.Add(share);
        text.ContextMenu = menu;
    }
}