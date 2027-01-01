using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;

namespace SharedChat;

internal static class L
{
    private static string Setting => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharedGPTChat", "language.txt");
    private static bool Detect()
    {
        try
        {
            if (File.Exists(Setting))
            {
                string saved=File.ReadAllText(Setting).Trim();
                if (saved is "en" or "ru") return saved=="en";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName!="ru";
    }
    public static bool English {get;set;}=Detect();
    public static string Pick(string ru,string en) => English ? en : ru;
    public static string Service(string ru) => English ? ServiceEnglish.Translate(ru) : ru;
    internal static void Save(bool english)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Setting)!);
        File.WriteAllText(Setting,english?"en":"ru");
        English=english;
    }
}

public partial class MainWindow
{
    private void ApplyLanguage()
    {
        Language=XmlLanguage.GetLanguage(L.Pick("ru-RU","en-US"));
        Title=L.Pick("Общий чат GPT","Shared GPT Chat");
#if SHARED_GPT_PREVIEW
        Title += L.Pick(" · Тестовая версия 1.9.0", " · 1.9.0 Preview");
#endif
        SignInLanguage.Content=ShellLanguage.Content=L.Pick("English","Русский");
    }

    private void OnLanguage(object sender,RoutedEventArgs args)
    {
        if(working || transfer!=null || classicJob!=null || closed || Shade.IsVisible) return;
        if(AgentTaskBusy || agentTrust != null || reviewDrafts.Count != 0)
        {
            ShowNotice(L.Pick("Смена языка закроет окно. Завершите задания, сохраните ответы и отзовите разрешение на новые задачи.",
                "Switching languages closes this window. Finish active tasks, save replies and revoke permission for future tasks first."));
            return;
        }
        if(!string.IsNullOrEmpty(Code.Text) || !string.IsNullOrEmpty(Draft.Text) || attachment!=null || classicAttachment!=null || retry!=null ||
           drafts.Any(d=>d.Key!=current?.Id && (!string.IsNullOrEmpty(d.Value.Text) || d.Value.File!=null || d.Value.Retry!=null)))
        {
            ShowNotice(L.Pick("Сначала завершите ввод кода или сохраните черновики и вложения.",
                "Finish entering the code or save your drafts and attachments first."));
            return;
        }
        try
        {
            L.Save(!L.English);
            bool connected=classicPanel!=null;
            string? roomId=current?.Id;
            var next=new MainWindow {Width=Width,Height=Height,WindowStartupLocation=WindowStartupLocation.Manual,Left=Left,Top=Top};
            if (WindowState==WindowState.Maximized) next.WindowState=WindowState.Maximized;
            Application.Current.MainWindow=next;
            next.Show();
            Close();
            if (account!=null) _=next.RestoreLanguageView(roomId,connected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ShowNotice(L.Pick("Не удалось сохранить язык.","Could not save your language preference.")); }
    }

    private async Task RestoreLanguageView(string? roomId,bool connected)
    {
        for(int i=0;i<600 && !closed && working;i++) await Task.Delay(100);
        if(closed || account==null || working) return;
        if (roomId!=null && current?.Id!=roomId && chats.FirstOrDefault(x=>x.Id==roomId) is Room room)
            await Run(()=>SelectChat(room));
        if(connected) ShowNotice(L.Pick("Язык изменён. Подключите Classic заново для выбранной комнаты.",
            "Language changed. Reconnect Classic to use it in the selected room."));
    }
}