using System.IO;
using System.Runtime.InteropServices;
using UIA = System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;

namespace SharedChat;

internal static partial class ClassicWindows
{
    internal sealed record GeneratedFile(string Name,string AuthorKey,string PreviewKey);
    internal sealed record Output(GeneratedFile? File,string? Text);
    private sealed record Card(GeneratedFile File,Element Download);
    private static readonly string[] PreviewPrefixes = ["Открыть предпросмотр файла ", "Open file preview for ", "Open file preview ", "Preview file "];
    private static bool IsDownload(Element e) => Button(e,"Скачать файл","Download file");
    private static bool IsCopy(Element e) => Button(e,"Копировать","Copy","Copy response","Скопировать ответ");
    private static bool IsFeedback(Element e) => Button(e,"Оценить ответ","Rate response","Good response","Хороший ответ");
    private static string? Preview(Element e)
    {
        if (e.Current.ControlType!=UIA.ControlType.Button) return null;
        string label=e.Current.Name;
        foreach(var prefix in PreviewPrefixes)
            if (label.StartsWith(prefix,StringComparison.Ordinal)) return label[prefix.Length..].Trim();
        return null;
    }

    private static bool SafeName(string name) =>
        name.Length is > 0 and <= 180 && name == name.Trim() && name == Path.GetFileName(name) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars())<0 && !name.EndsWith('.') && Path.HasExtension(name) &&
        !name.Any(c=>char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') &&
        !System.Text.RegularExpressions.Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]) *(?:\.|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static ChatError MissingCard() => new(L.Pick("Не удалось однозначно определить файл в ответе Classic. Укажите файл на панели.","Could not verify the Classic attachment. Choose the file on the panel."));
    private static Card[] Cards(Element[] body, string author)
    {
        var cards = new List<Card>();
        string? pending=null;
        string? previewKey=null;
        bool named=false;
        foreach(var item in body)
        {
            if (Preview(item) is string name)
            {
                if (pending!=null || !SafeName(name)) throw MissingCard();
                pending=name;
                previewKey=Key(item);
                named=false;
            }
            else if (IsDownload(item))
            {
                if(pending==null || !named) throw MissingCard();
                cards.Add(new(new(pending,author,previewKey!),item));
                pending=null;
            }
            else if (pending!=null && item.Current.ControlType==UIA.ControlType.Text && item.Current.Name==pending)
                named=true;
        }
        if(pending!=null) throw MissingCard();
        return cards.ToArray();
    }

    // Only the completed assistant turn immediately preceding the user's command.
    private static (Element[] Body,string Author,Element End) Previous(Element doc,Request request,bool submitted)
    {
        var region=Transcript(doc) ?? throw MissingCard();
        var turns=Turns(region);
        int n=request.Before.Length;
        if (n==0 || turns.Length!=n+(submitted?1:0) || !turns.Take(n).Select(Key).SequenceEqual(request.Before))
            throw MissingCard();
        var items=region.FindAll(UIA.TreeScope.Children,UIA.Condition.TrueCondition).Cast<Element>().ToArray();
        int begin=Array.FindLastIndex(items,x=>Key(x)==request.Before[^1]);
        int end=submitted ? Array.FindLastIndex(items,x=>Key(x)==Key(turns[n])) : items.Length;
        if (begin<0 || end<=begin+1) throw MissingCard();
        var turn=items[(begin+1)..end];
        if (turn.Any(x=>Button(x,"Продолжить создание","Continue generating","Повторить попытку","Retry"))) throw MissingCard();
        var authors=turn.Select((x,i)=>(x,i)).Where(v=>IsAI(v.x)).ToArray();
        if(authors.Length!=1) throw MissingCard();
        int author=authors[0].i;
        int feedback=Array.FindIndex(turn,author+1,IsFeedback);
        if (feedback<0) throw MissingCard();
        int copy=Array.FindLastIndex(turn,feedback,feedback-author,IsCopy);
        if (copy<=author+1) throw MissingCard();
        return (turn[(author+1)..copy],Key(turn[author]),turn[copy]);
    }

    private static Output Inspect(Element doc,Request request,ClassicCommand command)
    {
        if (request.Before.Length==0) return new(null,null);
        var (body,author,end)=Previous(doc,request,false);
        var cards=Cards(body,author);
        if (command.Kind==CommandKind.LastAnswer)
        {
            if (cards.Length!=0 || body.Any(x=>x.Current.ControlType==UIA.ControlType.StatusBar))
                throw new ChatError(L.Pick("В ответе есть вложение. Уточните, какой файл отправить.","The answer includes an attachment. Specify which file to send."));
            string text=Between(doc,body[0],end);
            if (text.Length is 0 or >12000 || text.Contains('\0')) throw new ChatError(L.Pick("В сообщении должно быть от 1 до 12 000 знаков.","Messages must have 1–12,000 characters."));
            return new(null,text);
        }
        if (cards.Length==0) return new(null,null);
        if (command.Kind==CommandKind.NamedFile) cards=cards.Where(c=>string.Equals(c.File.Name,command.Payload,StringComparison.OrdinalIgnoreCase)).ToArray();
        if (cards.Length!=1) throw new ChatError(L.Pick("Укажите одно точное имя файла из последнего ответа Classic.","Specify one exact filename from the last Classic response."));
        return new(cards[0].File,null);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd,uint cmd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    private static void Invoke(Element button)
    {
        if (!button.Current.IsEnabled || !button.TryGetCurrentPattern(UIA.InvokePattern.Pattern,out var p)) throw MissingCard();
        ((UIA.InvokePattern)p).Invoke();
    }

    // Accept only a newly opened, owned Classic Save As with the exact suggested filename.
    private static bool OwnedBy(IntPtr popup,IntPtr window)
    {
        if (popup==IntPtr.Zero || popup==window || GetWindow(popup,4)!=window || !IsClassic(window)) return false;
        GetWindowThreadProcessId(window,out uint host);
        GetWindowThreadProcessId(popup,out uint child);
        return host!=0 && host==child;
    }

    private static Element? ById(Element root,UIA.ControlType type,string id) =>
        root.FindFirst(UIA.TreeScope.Descendants,new UIA.AndCondition(TypeOf(type),new UIA.PropertyCondition(Element.AutomationIdProperty,id)));

    private static async Task SaveCard(IntPtr window, Request request, GeneratedFile file,string path,CancellationToken ct)
    {
        var (doc,page)=Document(window);
        if (page!=request.Page || Key(doc)!=request.Document || GetForegroundWindow()!=window) throw MissingCard();
        var (body,author,_)=Previous(doc,request,true);
        var found=Cards(body,author).Where(c=>c.File==file).ToArray();
        if(found.Length!=1 || File.Exists(path)) throw MissingCard();
        ct.ThrowIfCancellationRequested();
        if (GetForegroundWindow()!=window) throw MissingCard();
        Invoke(found[0].Download);
        for (int count=0;count<100;count++)
        {
            await Task.Delay(130,ct).ConfigureAwait(false);
            IntPtr popup=GetForegroundWindow();
            if (popup==window || popup==IntPtr.Zero) continue;
            if (!OwnedBy(popup,window)) throw new ChatError(L.Pick("Не удалось проверить принадлежность окна сохранения к Classic.","Could not verify that the save dialog belongs to Classic."));
            var dialog=Element.FromHandle(popup);
            if(dialog.Current.Name is not ("Save As" or "Сохранить как" or "Сохранение" or "Сохранить как…")) throw MissingCard();
            var host=ById(dialog,UIA.ControlType.ComboBox,"FileNameControlHost");
            var editor=host==null ? null : ById(host,UIA.ControlType.Edit,"1001");
            var save=ById(dialog,UIA.ControlType.Button,"1");
            if(editor==null || save==null || !save.Current.IsEnabled) continue;
            if(save.Current.Name is not ("Сохранить" or "Save") || !editor.TryGetCurrentPattern(UIA.ValuePattern.Pattern,out var data))
                throw MissingCard();
            var entry=(UIA.ValuePattern)data;
            if (entry.Current.Value!=file.Name || GetForegroundWindow()!=popup) throw new ChatError(L.Pick("Имя файла в Classic изменилось. Ничего не отправлено.","The filename changed in Classic. Nothing was sent."));
            ct.ThrowIfCancellationRequested();
            entry.SetValue(path);
            if (entry.Current.Value!=path || File.Exists(path) || !OwnedBy(popup,window) || GetForegroundWindow()!=popup) throw MissingCard();
            ct.ThrowIfCancellationRequested();
            Invoke(save);
            for (int i=0;i<120 && IsWindow(popup) && IsWindowVisible(popup);i++) await Task.Delay(100,ct).ConfigureAwait(false);
            if(IsWindow(popup) && IsWindowVisible(popup)) throw new ChatError(L.Pick("Classic не завершил сохранение. Проверьте окно приложения.","Classic did not finish saving. Check its window."));
            return;
        }
        throw new ChatError(L.Pick("Classic не показал окно «Сохранить как». Укажите файл на панели.","No Save As dialog in Classic. Choose the file on the panel."));
    }

    internal sealed class TemporaryCopy : IDisposable
    {
        private readonly DirectoryInfo folder=Directory.CreateTempSubdirectory("SharedGPT-");
        public string? FilePath {get; private set;}
        internal string For(string name)
        {
            if(FilePath!=null || !SafeName(name) || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw MissingCard();
            return FilePath=Path.Combine(folder.FullName,name);
        }
        public void Dispose()
        {
            try
            {
                if(folder.Exists && !File.GetAttributes(folder.FullName).HasFlag(FileAttributes.ReparsePoint))
                {
                    if (FilePath!=null) File.Delete(FilePath);
                    Directory.Delete(folder.FullName,false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static async Task<LocalFile> Fetch(IntPtr window,Request request,GeneratedFile file,TemporaryCopy copy,CancellationToken ct)
    {
        string path=copy.For(file.Name);
        await Task.Run(()=>SaveCard(window,request,file,path,ct),ct);
        // Wait for Classic's final name and a closed writer. Never search the user's Downloads.
        long prior=0;
        var started=Environment.TickCount64;
        while (Environment.TickCount64-started<10*60*1000)
        {
            await Task.Delay(350,ct);
            if (!File.Exists(path)) continue;
            if ((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0 ||
                File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint)) throw MissingCard();
            try
            {
                using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
                if(read.Length>0 && read.Length==prior) return new LocalFile(path);
                prior=read.Length;
            }
            catch(IOException) {prior=0;}
        }
        throw new ChatError(L.Pick("Не удалось получить оригинал из Classic за 10 минут.","Could not retrieve the original file from Classic within 10 minutes."));
    }
}