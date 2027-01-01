using System.IO;
using System.Text;
using System.Windows;
using UIA = System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;

namespace SharedChat;

internal static partial class ClassicWindows
{
    internal sealed record Request(string Page, string Document, string Prompt, string[] Before)
    {
        // Only a local, nonce-bound private task can set this flag. Panel commands cannot.
        internal bool IsPrivateTask { get; init; }
    }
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
    internal static bool PromptMatches(Request start, string submitted) =>
        start.Prompt == submitted && (!start.IsPrivateTask || FreshTaskPage(start.Page, start.Before.Length) &&
            start.Prompt.Length > 41 && start.Prompt.StartsWith("Request ", StringComparison.Ordinal) &&
            Guid.TryParseExact(start.Prompt.AsSpan(8, 32), "N", out var id) && id != Guid.Empty && start.Prompt[40] == ' ');

    internal static bool SamePage(string before,string page,int count) =>
        before==page || (count==0 && (before=="/" || before.StartsWith("/?",StringComparison.Ordinal)) &&
        page.StartsWith("/c/",StringComparison.Ordinal) && before.Contains("temporary-chat=true")==page.Contains("temporary-chat=true"));

    private static bool LocalPage(string page) => page.StartsWith("/c/local-chatgpt%3A",StringComparison.OrdinalIgnoreCase) ||
        page.StartsWith("/c/local-chatgpt:",StringComparison.OrdinalIgnoreCase);
    internal static bool CanRebaseEmptyTask(Request start, string page, int turns, string? boundTurn,
        bool foreground, bool generating) =>
        start.IsPrivateTask && boundTurn == null && foreground && !generating &&
        FreshTaskPage(page, turns) && PromptMatches(start, start.Prompt);

    // A blank local placeholder may acquire a permanent URL between polls.
    // Keep the original document, temporary mode and single turn. This only
    // permits reading the prompt. It must still match in full before any reply.
    internal static bool CanFollowSavedTask(Request start, string document, string page,
        string[] turnIds, string? boundTurn, string? boundPage) =>
        start.IsPrivateTask && LocalPage(start.Page) && PromptMatches(start, start.Prompt) &&
        start.Document == document && turnIds.Length == 1 &&
        (boundTurn == null || turnIds[0] == boundTurn) &&
        (boundPage == null || boundPage == start.Page || boundPage == page) &&
        page.StartsWith("/c/", StringComparison.Ordinal) && page.Length > 3 && !LocalPage(page) &&
        start.Page.Contains("temporary-chat=true") == page.Contains("temporary-chat=true");

    internal static Reply? ReadAnswer(IntPtr window, ref Request start, ref string? boundTurn, ref string? boundPage, Action? matched = null)
    {
        var (doc, page) = Document(window);
        int n = start.Before.Length;
        var region = Transcript(doc);
        var turns = Turns(region);
        string document = Key(doc);
        if (document != start.Document || (!SamePage(start.Page,page,n) &&
            !CanFollowSavedTask(start, document, page, turns.Select(Key).ToArray(), boundTurn, boundPage)))
        {
            // Switching a blank composer into Temporary Chat can replace the document.
            // Never rebind once any turn was seen, or to an existing conversation.
            if (!CanRebaseEmptyTask(start, page, turns.Length, boundTurn, GetForegroundWindow() == window,
                region != null && Generating(region)))
                throw TaskContextRefused(start, L.Pick("Диалог Classic сменился. Запрос отменён.","The Classic chat changed. Request cancelled."));
            start = start with { Document = document, Page = page };
            return null;
        }
        if (turns.Length < n || turns.Length > n+1 || !turns.Take(n).Select(Key).SequenceEqual(start.Before))
            throw TaskContextRefused(start, L.Pick("История Classic изменилась. Отправка отменена.","The Classic history changed. Send cancelled."));
        if (turns.Length == n)
        {
            if (boundTurn != null) throw TaskContextRefused(start, L.Pick("Запрос больше не виден. Отправка отменена.","Prompt no longer visible. Send cancelled."));
            return null;
        }
        // Classic first assigns a local URL, then persists the same UI turn at its final URL.
        // A pre-existing conversation with identical text must never satisfy a fresh request.
        // For a private task the full prompt includes a fresh 128-bit identifier.
        // A fast reply may finish before the Stop button is observed. In this case
        // the exact turn text, original document and empty baseline still have to match.
        if (!start.IsPrivateTask && boundTurn == null && n == 0 && !LocalPage(page) &&
            region!.FindFirst(UIA.TreeScope.Descendants,new UIA.AndCondition(TypeOf(UIA.ControlType.Button),
                new UIA.OrCondition(new UIA.PropertyCondition(Element.NameProperty,"Остановить"),
                                    new UIA.PropertyCondition(Element.NameProperty,"Stop generating"),
                                    new UIA.PropertyCondition(Element.NameProperty,"Stop")))) == null)
            throw new ChatError(L.Pick("Не удалось подтвердить начало нового ответа. Отправка отменена.","Could not confirm a new response. Send cancelled."));
        string binding=Key(turns[n]);
        boundTurn ??= binding;
        if (boundTurn != binding || (boundPage != null && page != boundPage && !LocalPage(boundPage) && boundPage!=start.Page))
            throw TaskContextRefused(start, L.Pick("Запрос или диалог сменился. Отправка отменена.","The prompt or conversation changed. Send cancelled."));
        boundPage=page;
        var children=region!.FindAll(UIA.TreeScope.Children, UIA.Condition.TrueCondition).Cast<Element>().ToArray();
        int anchor=Array.FindLastIndex(children,x=>Key(x)==binding);
        if (anchor<0) throw TaskContextRefused(start, L.Pick("Запрос изменился. Отправка отменена.","Prompt changed. Send cancelled."));
        var tail=children[(anchor+1)..];
        int qEnd = Array.FindIndex(tail,x=>Button(x,"Скопировать сообщение","Copy message"));
        if (qEnd < 1) return null;
        string asked = Between(doc,tail[0],tail[qEnd]);
        if (!PromptMatches(start, asked))
            throw TaskContextRefused(start, L.Pick("Текст запроса изменился. Ответ не отправлен.","The prompt text changed. No reply was sent."));
        matched?.Invoke();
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

    internal static async Task<string> Wait(IntPtr window, Request start, CancellationToken ct, Func<Task>? started = null)
    {
        string? boundTurn=null, boundPage=null;
        Reply? previous=null;
        while (true)
        {
            await Task.Delay(boundTurn==null ? 420 : 1100,ct);
            bool matched = false;
            var result = await Task.Run(()=>ReadAnswer(window,ref start,ref boundTurn,ref boundPage,()=>matched=true),ct).WaitAsync(TimeSpan.FromSeconds(8),ct);
            if (matched && started != null)
            {
                ct.ThrowIfCancellationRequested();
                await started();
                started = null;
            }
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
        if (TutorialOpen || classicHint == null || classicPeople?.SelectedItem is not Target to || current?.IsVault != false ||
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
            hint.Text=L.Pick("Нажмите Enter в Classic. Готовый ответ получит только ","Press Enter in Classic. The answer will go only to ") + to.Label + ".";
            // Limit an unused authorization, never the bound answer.
            var answer=await ClassicWindows.Wait(window,start,ct,() =>
            {
                job.CancelAfter(Timeout.InfiniteTimeSpan);
                hint.Text=L.Pick("Жду ответа для ","Waiting for the answer for ")+to.Label;
                return Task.CompletedTask;
            });
            ct.ThrowIfCancellationRequested();
            if (classicJob != job || closed || saved != account || room != current?.Id || window != classicWindow ||
                classicPeople?.SelectedItem is not Target check || check != to ||
                !members.Any(m=>m.Id == to.Id && m.Id != me.Id)) return;
            ClassicCommand.CheckAnswer(answer);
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
