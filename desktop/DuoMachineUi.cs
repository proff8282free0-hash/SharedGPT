using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SharedChat;

// State follows one owner's file selection only. No raw command or output from
// either partner is ever fed into process selection, arguments or working paths.
internal static class DuoMachineUi
{
    private sealed class Report
    {
        internal string? Versions, LastOperation, Shared;
        internal string Summary => string.Join("\n", new[] { Versions, LastOperation }.Where(s => s != null));
        internal void BeginProjectChoice()
        {
            LastOperation = null;
            Shared = null;
        }
    }
    // Each successful write replaces Files, invalidating the entire local report
    // and its opt-in. Do not mix pre-edit tests with the new file contents.
    private static readonly ConditionalWeakTable<IReadOnlyList<DuoFiles.Entry>, Report> Reports = new();
    internal static string? ForModel(DuoFiles files) => Reports.TryGetValue(files.Files, out var report) ? report.Shared : null;

#if SHARED_GPT_SMOKE
    internal static void SeedForCheck(DuoFiles selection)
    {
        var report = Reports.GetValue(selection.Files, _ => new Report());
        report.Versions = "versions";
        report.LastOperation = "first-build";
        report.Shared = report.Summary;
        report.BeginProjectChoice();
        if (report.Summary != "versions" || ForModel(selection) != null)
            throw new Exception("A new project choice retained an old operation or share approval");
        report.Versions = null;
        report.LastOperation = "latest-test";
        if (report.Summary != "latest-test" || ForModel(selection) != null)
            throw new Exception("Stale or auto-shared machine report");
        report.Shared = report.Summary;
    }
#endif

    internal static void Show(Window owner, DuoFiles files, Func<Task>? verifyAccess = null, CancellationToken token = default)
    {
        if (token.IsCancellationRequested || !owner.IsVisible) return;
        var report = Reports.GetValue(files.Files, _ => new Report());
        var root = new DockPanel { Margin = new Thickness(20) };
        var body = new StackPanel();
        var window = new Window
        {
            Owner = owner, Title = L.Pick("Инструменты этого ПК", "Tools on this PC"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontSize = 14,
            Width = Math.Min(740, SystemParameters.WorkArea.Width), Height = Math.Min(650, SystemParameters.WorkArea.Height),
            MinWidth = Math.Min(420, SystemParameters.WorkArea.Width), MinHeight = Math.Min(320, SystemParameters.WorkArea.Height),
            UseLayoutRounding = true, Content = root
        };
        window.SetResourceReference(Control.BackgroundProperty, "Surface");
        window.SetResourceReference(Control.ForegroundProperty, "Ink");
        TextBlock Line(string text, bool strong = false)
        {
            var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,8),
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
            body.Children.Add(line);
            return line;
        }
        static Button ActionButton(string caption, bool primary = false)
        {
            var b = new Button { Content = caption, Padding = new Thickness(12,7,12,7),
                Margin = new Thickness(0,3,7,5), HorizontalAlignment = HorizontalAlignment.Left };
            if (!primary) b.SetResourceReference(FrameworkElement.StyleProperty, "Soft");
            return b;
        }
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var scroll = new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0)
        };
        root.Children.Add(scroll);
        Line(L.Pick("Локальная проверка", "Local checks"), true).FontSize = 19;
        Line(L.Pick("Выберите проверку. Версии Git, Python, Node.js и .NET можно узнать без запуска программ.",
            "Choose a check. Git, Python, Node.js and .NET versions can be read without launching them."));
        var tools = new WrapPanel();
        body.Children.Add(tools);
        var versions = ActionButton(L.Pick("Узнать версии", "Check versions"));
        var build = ActionButton(L.Pick("Собрать .NET…", "Build .NET…"));
        var test = ActionButton(L.Pick("Проверить тесты .NET…", "Run .NET tests…"));
        tools.Children.Add(versions); tools.Children.Add(build); tools.Children.Add(test);
        string projectHint = L.Pick("Выберите доверенный .csproj в этой папке. Зависимости должны быть восстановлены заранее.",
            "Choose a trusted .csproj in this folder. Dependencies must already be restored.");
        build.ToolTip = test.ToolTip = projectHint;
        var confirmation = Line(L.Pick("Проверка проекта · один запуск", "Project check · one run"), true);
        var command = Line("");
        command.FontFamily = new FontFamily("Consolas");
        command.FontSize = 13;
        command.SetResourceReference(TextBlock.BackgroundProperty, "Canvas");
        var prerequisites = Line(projectHint);
        var risk = Line(L.Pick("Сборка и тесты могут выполнять код проекта, импортов и зависимостей с вашими правами, обращаться к сети и изменять файлы за пределами папки. Программа не проверяет весь код. Продолжайте только для знакомого проекта.",
            "Builds and tests can execute project, import and dependency code with your permissions, use the network and change files outside this folder. The app does not verify all code. Continue only for a project you trust."), true);
        risk.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var allow = new CheckBox { HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = L.Pick("Я доверяю этому проекту и разрешаю один запуск показанной команды.",
                "I trust this project and authorize one run of the command above.") }};
        AutomationProperties.SetName(allow, ((TextBlock)allow.Content).Text);
        body.Children.Add(allow);
        var run = ActionButton(L.Pick("Выполнить один раз", "Run once"), true);
        body.Children.Add(run);
        var summaryTitle = Line(L.Pick("Сводка на этом ПК · только последний запуск", "Summary on this PC · latest run only"), true);
        summaryTitle.Margin = new Thickness(0, 12, 0, 4);
        var summary = Line("");
        var share = new CheckBox { HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = L.Pick("Добавлять эту сводку в следующие запросы моего Codex в этой задаче. В чат уйдёт только проверенный мной ответ.",
                "Include this summary in future requests to my Codex for this task. Only the reply I review is sent to the chat.") }};
        AutomationProperties.SetName(share, ((TextBlock)share.Content).Text);
        body.Children.Add(share);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,8) };
        status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        var close = ActionButton(L.Pick("Готово", "Done"), true);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(close);
        DuoMachine.Plan? plan = null;
        bool ended = false;
        CancellationTokenSource? active = null;
        void Render()
        {
            bool busy = active != null;
            tools.IsEnabled = !busy;
            allow.IsEnabled = !busy;
            run.IsEnabled = !busy && plan != null && allow.IsChecked == true;
            confirmation.Visibility = command.Visibility = prerequisites.Visibility = risk.Visibility = allow.Visibility = run.Visibility =
                plan == null ? Visibility.Collapsed : Visibility.Visible;
            command.Text = plan?.Display ?? "";
            summary.Text = report.Summary.Length == 0 ? L.Pick("Пока нет результатов.", "No results yet.") : report.Summary;
            share.IsEnabled = !busy && report.Summary.Length != 0;
            close.Content = busy ? L.Pick("Остановить", "Stop") : L.Pick("Готово", "Done");
        }
        void Clear()
        {
            plan = null;
            allow.IsChecked = false;
            share.IsChecked = false;
            report.Shared = null;
            status.Text = "";
            Render();
        }
        void Failure(Exception ex)
        {
            status.Text = ex is ChatError ? ex.Message : ex is OperationCanceledException ?
                L.Pick("Запуск отменён.", "Run cancelled.") :
                L.Pick("Проверка не удалась. Проверьте проект и доступ.", "Check failed. Verify the project and access.");
        }
        void Choose(bool tests)
        {
            if (active != null || ended || token.IsCancellationRequested) return;
            Clear();
            var picker = new OpenFileDialog { Filter = L.Pick("Проект .NET|*.csproj", ".NET project|*.csproj"), InitialDirectory = files.Folder,
                CheckFileExists = true, CheckPathExists = true, DereferenceLinks = false, RestoreDirectory = true, AddToRecent = false,
                Title = L.Pick("Выберите доверенный проект", "Choose a trusted project") };
            try
            {
                if (picker.ShowDialog(window) != true || token.IsCancellationRequested || ended) return;
                report.BeginProjectChoice();
                files.Verify();
                plan = DuoMachine.Prepare(files.Folder, picker.FileName, tests);
            }
            catch (Exception ex) { Failure(ex); }
            finally { if (!ended) Render(); }
            // Keep the new command and its approval reachable when the viewport is short.
            if (plan != null && !ended) confirmation.BringIntoView();
        }
        versions.Click += (_, _) =>
        {
            if (active != null || token.IsCancellationRequested) return;
            Clear();
            report.Versions = null;
            try { report.Versions = DuoMachine.Versions(); }
            catch (Exception ex) { Failure(ex); }
            Render();
            summaryTitle.BringIntoView();
        };
        build.Click += (_, _) => Choose(false);
        test.Click += (_, _) => Choose(true);
        share.Checked += (_, _) => { if (share.IsEnabled) report.Shared = report.Summary; };
        share.Unchecked += (_, _) => report.Shared = null;
        allow.Checked += (_, _) => Render();
        allow.Unchecked += (_, _) => Render();
        run.Click += async (_, _) =>
        {
            if (plan is not { } exact || active != null || allow.IsChecked != true || token.IsCancellationRequested || ended) return;
            active = CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct = active.Token;
            allow.IsChecked = false;
            report.Shared = null;
            share.IsChecked = false;
            report.LastOperation = null;
            Render();
            status.Text = L.Pick("Идёт проверка…", "Checking…");
            try
            {
                if (verifyAccess != null) await verifyAccess();
                ct.ThrowIfCancellationRequested();
                if (ended || !window.IsVisible || !ReferenceEquals(plan, exact)) return;
                files.Verify();
                var result = await DuoMachine.Run(exact, ct);
                ct.ThrowIfCancellationRequested();
                report.LastOperation = result;
                status.Text = L.Pick("Проверьте сводку перед передачей.", "Review the summary before sharing.");
            }
            catch (Exception ex) { Failure(ex); }
            finally
            {
                active.Dispose(); active = null; plan = null;
                if (!ended) Render();
                if (!ended && token.IsCancellationRequested) window.Close();
            }
        };
        window.Closing += (_, e) =>
        {
            if (active != null) { e.Cancel = true; active.Cancel(); }
        };
        window.Closed += (_, _) => ended = true;
        close.Click += (_, _) => { if (active != null) active.Cancel(); else window.Close(); };
        using var onStop = token.Register(() => window.Dispatcher.InvokeAsync(() => { if (!ended) window.Close(); }));
        Render();
        share.IsChecked = report.Shared != null;
        window.ShowDialog();
    }
}
