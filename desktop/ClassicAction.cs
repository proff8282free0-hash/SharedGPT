using System.IO;
using System.Text;
using System.Windows;
using UIA = System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;

namespace SharedChat;

internal static partial class ClassicWindows
{
    internal sealed record Request(string Page, string Document, string Prompt, string[] Before);
    internal sealed record Reply(string Page, string MessageId, string Text);
    private static UIA.Condition TypeOf(UIA.ControlType type) => new UIA.PropertyCondition(Element.ControlTypeProperty, type);
    private static string Key(Element element) => string.Join(".", element.GetRuntimeId());
    private static string Value(Element element) =>
        element.TryGetCurrentPattern(UIA.ValuePattern.Pattern, out var p) ? ((UIA.ValuePattern)p).Current.Value : "";
    internal static string Clean(string text) => text.Replace("\r\n","\n").Replace('\r','\n').Replace('\u00a0',' ').Trim();
    private static (Element Doc, string Page) Document(IntPtr window)
    {
        if (!IsClassic(window)) throw new ChatError(L.Pick("Окно Classic закрыто.","The Classic window is closed."));
        var doc = Element.FromHandle(window).FindFirst(UIA.TreeScope.Descendants, new UIA.AndCondition(
            TypeOf(UIA.ControlType.Document), new UIA.PropertyCondition(Element.AutomationIdProperty, "RootWebArea")));
        if (doc == null || !Uri.TryCreate(Value(doc), UriKind.Absolute, out var page) ||
            page.Scheme != "https" || page.Host != "chatgpt.com" || !page.IsDefaultPort ||
            !string.IsNullOrEmpty(page.UserInfo) || !(page.AbsolutePath == "/" || page.AbsolutePath.Contains("/c/")))
            throw new ChatError(L.Pick("Откройте диалог на chatgpt.com в приложении ChatGPT Classic.","Open a conversation on chatgpt.com in ChatGPT Classic."));
        return (doc, page.PathAndQuery);
    }

    private static Element? Transcript(Element doc) => doc.FindFirst(UIA.TreeScope.Descendants, new UIA.AndCondition(
        TypeOf(UIA.ControlType.Group), new UIA.OrCondition(
            new UIA.PropertyCondition(Element.NameProperty,"Разговор"),
            new UIA.PropertyCondition(Element.NameProperty,"Conversation"))));

    private static bool Heading(Element el) => el.Current.ControlType == UIA.ControlType.Text &&
        el.Current.LocalizedControlType is "заголовок" or "heading";
    private static Element[] Turns(Element? region) => region == null ? [] :
        region.FindAll(UIA.TreeScope.Children, new UIA.AndCondition(TypeOf(UIA.ControlType.Text), new UIA.OrCondition(
            new UIA.PropertyCondition(Element.NameProperty,"Вы сказали:"),
            new UIA.PropertyCondition(Element.NameProperty,"You said:")))).Cast<Element>().Where(Heading).ToArray();

    internal static Request Begin(IntPtr window)
    {
        var (doc, page) = Document(window);
        var edits = doc.FindAll(UIA.TreeScope.Descendants,TypeOf(UIA.ControlType.Edit)).Cast<Element>()
            .Where(e=>e.Current.Name is "Спросить ChatGPT" or "Ask ChatGPT" or "Message ChatGPT" or "Временный чат" or "Temporary Chat").ToArray();
        if (doc.FindFirst(UIA.TreeScope.Descendants,new UIA.AndCondition(TypeOf(UIA.ControlType.Button),
            new UIA.OrCondition(new UIA.PropertyCondition(Element.NameProperty,"Остановить"),
                                new UIA.PropertyCondition(Element.NameProperty,"Stop generating")))) != null)
            throw new ChatError(L.Pick("Дождитесь окончания предыдущего ответа.","Wait for the previous response to finish."));
        if (edits.Length != 1) throw new ChatError(L.Pick("Откройте обычный или временный чат в Classic. Проверьте язык интерфейса.","Open a standard or temporary chat in Classic. Check the interface language."));
        string prompt = Clean(Value(edits[0]));
        if (prompt.Length == 0) throw new ChatError(L.Pick("Сначала напишите запрос в Classic. Не нажимайте Enter до разрешения отправки.","Type a prompt in Classic first. Wait to press Enter until you authorize this reply."));
        if (edits[0].FindFirst(UIA.TreeScope.Descendants,TypeOf(UIA.ControlType.Image)) != null)
            throw new ChatError(L.Pick("Введите запрос обычным текстом без упоминания плагина.","Enter plain text without tagging a plugin."));
        return new(page, Key(doc), prompt, Turns(Transcript(doc)).Select(Key).ToArray());
    }

    // Range endpoints keep the transcript, header, generated UI and composer out of the result.
    private static string Between(Element doc, Element first, Element end)
    {
        if (!doc.TryGetCurrentPattern(UIA.TextPattern.Pattern,out var p)) throw new ChatError("Classic не предоставляет текст ответа.");
        var pattern=(UIA.TextPattern)p;
        var range=pattern.RangeFromChild(first);
        range.MoveEndpointByRange(System.Windows.Automation.Text.TextPatternRangeEndpoint.End,pattern.RangeFromChild(end),
            System.Windows.Automation.Text.TextPatternRangeEndpoint.Start);
        return Clean(range.GetText(-1).Replace("\ufffc",""));
    }
    private static bool IsAI(Element node) => Heading(node) && node.Current.Name is "ChatGPT сказал:" or "ChatGPT said:" or "ChatGPT ответил:";
    private static bool Button(Element node, params string[] labels) => node.Current.ControlType == UIA.ControlType.Button &&
        labels.Contains(node.Current.Name);
    internal static bool SamePage(string before,string page,int count) =>
        before==page || (count==0 && (before=="/" || before.StartsWith("/?",StringComparison.Ordinal)) &&
        page.StartsWith("/c/",StringComparison.Ordinal) && before.Contains("temporary-chat=true")==page.Contains("temporary-chat=true"));

    private static bool LocalPage(string page) => page.StartsWith("/c/local-chatgpt%3A",StringComparison.OrdinalIgnoreCase) ||
        page.StartsWith("/c/local-chatgpt:",StringComparison.OrdinalIgnoreCase);
    internal static Reply? ReadAnswer(IntPtr window, Request start, ref string? boundTurn, ref string? boundPage)
    {
        var (doc, page) = Document(window);
        int n = start.Before.Length;
        if (Key(doc) != start.Document || !SamePage(start.Page,page,n))
            throw new ChatError(L.Pick("Диалог Classic сменился. Запрос отменён.","The Classic chat changed. Request cancelled."));
        var region = Transcript(doc);
        var turns = Turns(region);
        if (turns.Length < n || turns.Length > n+1 || !turns.Take(n).Select(Key).SequenceEqual(start.Before))
            throw new ChatError(L.Pick("История Classic изменилась. Отправка отменена.","The Classic history changed. Send cancelled."));
        if (turns.Length == n)
        {
            if (boundTurn != null) throw new ChatError(L.Pick("Запрос больше не виден. Отправка отменена.","Prompt no longer visible. Send cancelled."));
            return null;
        }
        // Classic first assigns a local URL, then persists the same UI turn at its final URL.
        // A pre-existing conversation with identical text must never satisfy a fresh request.
        if (boundTurn == null && n == 0 && !LocalPage(page) &&
            region!.FindFirst(UIA.TreeScope.Descendants,new UIA.AndCondition(TypeOf(UIA.ControlType.Button),
                new UIA.OrCondition(new UIA.PropertyCondition(Element.NameProperty,"Остановить"),
                                    new UIA.PropertyCondition(Element.NameProperty,"Stop generating"),
                                    new UIA.PropertyCondition(Element.NameProperty,"Stop")))) == null)
            throw new ChatError(L.Pick("Не удалось подтвердить начало нового ответа. Отправка отменена.","Could not confirm a new response. Send cancelled."));
        string binding=Key(turns[n]);
        boundTurn ??= binding;
        if (boundTurn != binding || (boundPage != null && page != boundPage && !LocalPage(boundPage) && boundPage!=start.Page))
            throw new ChatError(L.Pick("Запрос или диалог сменился. Отправка отменена.","The prompt or conversation changed. Send cancelled."));
        boundPage=page;
        var children=region!.FindAll(UIA.TreeScope.Children, UIA.Condition.TrueCondition).Cast<Element>().ToArray();
        int anchor=Array.FindLastIndex(children,x=>Key(x)==binding);
        if (anchor<0) throw new ChatError(L.Pick("Запрос изменился. Отправка отменена.","Prompt changed. Send cancelled."));
        var tail=children[(anchor+1)..];
        int qEnd = Array.FindIndex(tail,x=>Button(x,"Скопировать сообщение","Copy message"));
        if (qEnd < 1) return null;
        string asked = Between(doc,tail[0],tail[qEnd]);
        if (asked != start.Prompt)
            throw new ChatError(L.Pick("Текст запроса изменился. Ответ не отправлен.","The prompt text changed. No reply was sent."));
        int author = Array.FindIndex(tail,qEnd+1,IsAI);
        if (author < 0) return null;
        int feedback = Array.FindIndex(tail,author+1,x=>Button(x,"Оценить ответ","Rate response","Good response","Хороший ответ"));
        if (feedback < 0) return null;
        int end = Array.FindLastIndex(tail,feedback,feedback-author,x=>Button(x,"Копировать","Copy","Copy response","Скопировать ответ"));
        if (end <= author+1) return null;
        if (tail.Any(x=>Button(x,"Продолжить создание","Continue generating","Повторить попытку","Retry"))) return null;
        if (tail.Skip(author+1).Take(end-author-1).Any(x=>IsAI(x) || x.Current.ControlType==UIA.ControlType.StatusBar))
            throw new ChatError(L.Pick("Не удалось отделить готовый ответ от служебного текста. Отправка отменена.","Could not isolate the final reply. Send cancelled."));
        string text = Between(doc,tail[author+1],tail[end]);
        return text.Length == 0 ? null : new(page, Key(turns[n])+"-"+Key(tail[author]), text);
    }

    internal static async Task<string> Wait(IntPtr window, Request start, CancellationToken ct)
    {
        string? boundTurn=null, boundPage=null;
        Reply? previous=null;
        while (true)
        {
            await Task.Delay(boundTurn==null ? 420 : 1100,ct);
            var result = await Task.Run(()=>ReadAnswer(window,start,ref boundTurn,ref boundPage),ct).WaitAsync(TimeSpan.FromSeconds(8),ct);
            if (previous != null && previous == result && IsClassic(window)) return previous.Text;
            previous = result;
        }
    }
}

public partial class MainWindow
{
    private async Task SendClassicOnce()
    {
        if (classicJob != null) { classicJob.Cancel(); return; }
        if (classicHint == null || classicPeople?.SelectedItem is not Target to || current?.IsVault != false ||
            account == null || !members.Any(m=>m.Id == to.Id && m.Id != me.Id)) return;
        var saved=account;
        var room=current.Id;
        var window=classicWindow;
        var local=classicAttachment;
        bool asFile=classicAsFile!.IsChecked==true;
        var hint=classicHint;
        using var job=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var ct=job.Token;
        classicJob=job;
        bool uploading=false;
        string? owned=null;
        ShowClassicOptions();
        hint.Text=L.Pick("Проверяю запрос в Classic…","Checking prompt in Classic…");
        try
        {
            var start=await Task.Run(()=>ClassicWindows.Begin(window),ct).WaitAsync(TimeSpan.FromSeconds(8),ct);
            hint.Text=L.Pick("Нажмите Enter в Classic. Готовый ответ получит только ","Press Enter in Classic. The answer will go only to ") + to.Label + L.Pick(". Ожидание до 10 минут.",". Waiting up to 10 minutes.");
            var answer=await ClassicWindows.Wait(window,start,ct);
            ct.ThrowIfCancellationRequested();
            if (classicJob != job || closed || saved != account || room != current?.Id || window != classicWindow ||
                classicPeople?.SelectedItem is not Target check || check != to ||
                !members.Any(m=>m.Id == to.Id && m.Id != me.Id)) return;
            if (answer.Contains('\0')) throw new ChatError(L.Pick("Classic вернул неподдерживаемый текст.","Classic returned unsupported text."));
            if (asFile)
            {
                string name=Path.Combine(Path.GetTempPath(), L.Pick("Ответ Classic ","Classic answer ")+$"{DateTime.Now:yyyy-MM-dd HH-mm-ss} {Guid.NewGuid().ToString("N")[..8]}.txt");
                await using (var output = new FileStream(name,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    owned=name;
                    await output.WriteAsync(Encoding.UTF8.GetBytes(answer),ct);
                }
                local=new LocalFile(name);
                answer=L.Pick("Ответ ChatGPT Classic","ChatGPT Classic answer");
            }
            if (answer.Length > 12000) throw new ChatError(L.Pick("Ответ длиннее 12 000 знаков. Используйте режим .txt для длинных ответов.","Answer exceeds 12,000 characters. Select .txt for long answers."));
            ct.ThrowIfCancellationRequested();
            job.CancelAfter(Timeout.InfiniteTimeSpan);
            uploading=true;
            hint.Text=L.Pick("Отправляю лично · ","Sending privately to ")+to.Label;
            var progress=new Progress<TransferStep>(s=>{
                if (classicJob==job && uploading)
                    hint.Text=s.Committing ? L.Pick("Завершаю отправку…","Finishing upload…") : $"{Bytes(s.Done)} / {Bytes(local?.Size ?? 0)}";
            });
            await saved.SendFromClassic(room,to.Id,answer,local,Guid.NewGuid(),((IProgress<TransferStep>)progress).Report,ct);
            uploading=false;
            if (classicJob!=job || closed || account!=saved || current?.Id!=room) return;
            classicAttachment=null;
            hint.Text=L.Pick("Отправлено лично · ","Sent privately to ")+to.Label+L.Pick(". Для следующего ответа нужно новое разрешение.",". Authorize the next answer separately.");
            ShowNotice(L.Pick("Ответ Classic отправлен лично · ","Classic reply sent privately to ")+to.Label);
            if (!working && !Shade.IsVisible) await Poll();
        }
        catch (OperationCanceledException) { hint.Text=uploading ? L.Pick("Передача прервана. Проверьте результат в чате.","Transfer interrupted. Check the chat.") : L.Pick("Ожидание отменено. Ответ не отправлен.","Cancelled. No reply was sent."); }
        catch (ChatError ex) { hint.Text=ex.Message; }
        catch (Exception) { hint.Text=uploading ? L.Pick("Нет подтверждения доставки. Проверьте чат.","No delivery receipt. Check the chat.") : L.Pick("Не удалось распознать ответ в окне Classic. Отправка отменена.","Could not read the Classic answer. Send cancelled."); }
        finally
        {
            if (owned != null) try { File.Delete(owned); } catch (Exception) { hint.Text+=L.Pick(" Не удалось удалить временный файл .txt."," Could not remove the temporary .txt file."); }
            if (classicJob==job) { classicJob=null; ShowClassicOptions(); }
        }
    }
}