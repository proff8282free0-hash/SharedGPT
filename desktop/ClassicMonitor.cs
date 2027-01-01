using System.IO;
using System.Text;
using System.Windows;
using UIA = System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;

namespace SharedChat;

internal static partial class ClassicWindows
{
    internal sealed record Intent(Request Request, ClassicCommand Command, Output Previous, string? Turn=null);
    internal static bool MatchesNewTurn(string draft,string submitted,string[] before,string[] now,bool sameDocument,bool sameDialog,bool foreground) =>
        sameDocument && sameDialog && foreground && !string.IsNullOrWhiteSpace(draft) && draft==submitted &&
        now.Length==before.Length+1 && now.Take(before.Length).SequenceEqual(before) &&
        now.All(s=>!string.IsNullOrEmpty(s)) && now.Distinct(StringComparer.Ordinal).Count()==now.Length;
    // With an existing conversation the previous UI turn IDs and the exact page
    // are stable anchors even if the answer completed before the next scan.
    // The full turn list and the submitted text are checked below before delivery.
    internal static bool AnchoredTask(Request prior, string page) =>
        prior.Before.Length > 0 && prior.Page == page && page.StartsWith("/c/", StringComparison.Ordinal);

    private static bool Generating(Element region) =>
        region.FindFirst(UIA.TreeScope.Descendants,new UIA.AndCondition(TypeOf(UIA.ControlType.Button),
            new UIA.OrCondition(new UIA.PropertyCondition(Element.NameProperty,"Остановить"),
                                new UIA.PropertyCondition(Element.NameProperty,"Stop generating"),
                                new UIA.PropertyCondition(Element.NameProperty,"Stop")))) != null;

    private static string Submitted(Element doc,Element region,string id)
    {
        var items=region.FindAll(UIA.TreeScope.Children,UIA.Condition.TrueCondition).Cast<Element>().ToArray();
        int begin=Array.FindLastIndex(items,x=>Key(x)==id);
        if (begin<0) return "";
        int end=Array.FindIndex(items,begin+1,x=>Button(x,"Скопировать сообщение","Copy message"));
        if (end<=begin+1 || items[(begin+1)..end].Any(x=>x.Current.ControlType!=UIA.ControlType.Text || Heading(x))) return "";
        return Between(doc,items[begin+1],items[end]);
    }

    // Only the foreground Classic editor is a command source. No clipboard, key hooks or text from other windows.
    internal static Intent? Scan(IntPtr window,Intent? pending,bool ownFile)
    {
        if (window==IntPtr.Zero || GetForegroundWindow()!=window) return null;
        var (doc,page)=Document(window);
        var edits=doc.FindAll(UIA.TreeScope.Descendants,TypeOf(UIA.ControlType.Edit)).Cast<Element>()
            .Where(e=>e.Current.Name is "Спросить ChatGPT" or "Ask ChatGPT" or "Message ChatGPT" or "Временный чат" or "Temporary Chat").ToArray();
        if (edits.Length!=1) return null;
        string draft=Clean(Value(edits[0]));
        if (pending==null && draft.Length==0) return null;
        if (pending==null && ClassicCommand.Parse(draft)==null) return null;
        var region=Transcript(doc);
        var ids=Turns(region).Select(Key).ToArray();
        if (pending!=null)
        {
            var r=pending.Request;
            if (r.Document!=Key(doc) || !SamePage(r.Page,page,r.Before.Length)) return null;
            if (ids.Length==r.Before.Length+1 && region!=null)
            {
                // A fast response may complete between polls. Without a trusted anchor, fail closed.
                bool live = Generating(region);
                if (pending.Command.Kind == CommandKind.Task && !live && !AnchoredTask(r, page))
                    throw new ChatError(L.Pick("Не удалось подтвердить новый запрос Classic. Задание не отправлено. Откройте «Задания ИИ» в беседе.",
                        "Could not verify the new Classic request. No task sent. Open AI tasks in the chat."));
                if (!live && pending.Command.Kind != CommandKind.Task) return null;
                string submitted=Submitted(doc,region,ids[^1]);
                if (!MatchesNewTurn(r.Prompt,submitted,r.Before,ids,true,true,GetForegroundWindow()==window)) return null;
                return pending with {Turn=ids[^1]};
            }
            if (!ids.SequenceEqual(r.Before)) return null;
            if (draft.Length==0) return pending;
            if (draft==r.Prompt) return pending;
        }
        var cmd=ClassicCommand.Parse(draft);
        if (cmd==null || GetForegroundWindow()!=window || (region!=null && Generating(region))) return null;
        if (edits[0].FindFirst(UIA.TreeScope.Descendants,TypeOf(UIA.ControlType.Image))!=null) return null;
        var request=new Request(page,Key(doc),draft,ids);
        var previous = !ownFile && cmd.Kind is CommandKind.NamedFile or CommandKind.ThisFile ||
                       cmd.Kind==CommandKind.LastAnswer ? Inspect(doc,request,cmd) : new Output(null,null);
        return new(request,cmd,previous);
    }

    internal static bool StillCurrent(IntPtr window,Intent intent)
    {
        var (doc,page)=Document(window);
        var region=Transcript(doc);
        if (region==null || Key(doc)!=intent.Request.Document || !SamePage(intent.Request.Page,page,intent.Request.Before.Length)) return false;
        var ids=Turns(region).Select(Key).ToArray();
        if (ids.Length==0 || ids[^1]!=intent.Turn || !MatchesNewTurn(intent.Request.Prompt,Submitted(doc,region,ids[^1]),
            intent.Request.Before,ids,true,true,true)) return false;
        if (intent.Previous.Text!=null)
        {
            var (body,_,end)=Previous(doc,intent.Request,true);
            if (Between(doc,body[0],end)!=intent.Previous.Text) return false;
        }
        return true;
    }
}

public partial class MainWindow
{
    private ClassicWindows.Intent? pendingCommand;
    private Person? pendingPerson;
    private long pendingUntil;
    private int classicEpoch;
    private bool scanning;
    private bool commandMode => classicAutomatic?.IsChecked==true;
    private void ClearIntent()
    {
        pendingCommand=null;
        pendingPerson=null;
        pendingUntil=0;
        classicEpoch++;
    }
    private void CancelCommands()
    {
        ClearIntent();
        classicJob?.Cancel();
    }
    private string CommandHint => L.Pick(
        "В Classic напишите «Отправь Ивану этот файл» или «Отправь Ивану задание Codex: Составь план». Вместо Codex можно указать Classic. Проверьте адресата до Enter.",
        "In Classic, type “Send this file to John” or “Send John a Codex task: Make a plan”. You can use Classic instead of Codex. Check the recipient before pressing Enter.");

    private async Task ObserveClassic()
    {
        if (scanning) return;
        if (!commandMode || classicJob!=null || classicPanel==null || classicHint==null || account==null || closed ||
            current?.IsVault!=false || members.Length<2 || working || Shade.IsVisible || TutorialOpen ||
            ClassicWindows.GetForegroundWindow()!=classicWindow)
        {
            if (pendingCommand!=null)
            {
                ClearIntent();
                if (classicHint!=null && commandMode) classicHint.Text=CommandHint;
            }
            return;
        }
        if (pendingCommand!=null && Environment.TickCount64>pendingUntil) ClearIntent();
        var prior=pendingCommand;
        int epoch=classicEpoch;
        var window=classicWindow;
        var local=classicAttachment;
        var hint=classicHint;
        scanning=true;
        try
        {
            var next=await Task.Run(()=>ClassicWindows.Scan(window,prior,local!=null));
            if (epoch!=classicEpoch || classicJob!=null || classicPanel==null || window!=classicWindow ||
                current?.IsVault!=false || account==null || working || closed || Shade.IsVisible || TutorialOpen || local!=classicAttachment ||
                ClassicWindows.GetForegroundWindow()!=window)
            { ClearIntent(); return; }
            if (next==null)
            {
                if (prior!=null)
                {
                    ClearIntent();
                    hint.Text = prior.Command.Kind == CommandKind.Task
                        ? L.Pick("Команда изменилась или новое задание не подтверждено. Ничего не отправлено.",
                            "The command changed or a new turn could not be confirmed. Nothing was sent.")
                        : CommandHint;
                }
                return;
            }
            if (next.Turn==null)
            {
                if (!ReferenceEquals(next,prior))
                {
                    ClearIntent();
                    epoch=classicEpoch;
                    pendingPerson=next.Command.Resolve(members,me.Id);
                    string? name=next.Previous.File?.Name;
                    if(next.Command.Kind is CommandKind.ThisFile or CommandKind.NamedFile)
                        name=local?.Name ?? name ?? (next.Command.Kind==CommandKind.NamedFile ? next.Command.Payload : null);
                    if(next.Command.Kind==CommandKind.ThisFile && name==null)
                        throw new ChatError(L.Pick("В последнем ответе нет карточки файла. Укажите файл на панели.",
                            "No file card in the last response. Choose a file on the panel."));
                    pendingCommand=next;
                    pendingUntil=Environment.TickCount64+120000;
                    if(next.Command.Kind==CommandKind.Task)
                        name=L.Pick($"Задание · {next.Command.Model} · только текст", $"Task · {next.Command.Model} · text only");
                    hint.Text=L.Pick("После Enter лично · ","On Enter, send privately to ")+Display(pendingPerson)+(name==null?"":"\n"+Short(name,65));
                }
                return;
            }
            var bound=pendingPerson;
            ClearIntent();
            epoch=classicEpoch;
            if (bound==null || next.Command.Resolve(members,me.Id)!=bound) return;
            await DeliverCommand(next,bound,local);
        }
        catch (ChatError ex) { if (epoch==classicEpoch) { ClearIntent(); hint.Text=ex.Message; } }
        catch (Exception) { if (epoch==classicEpoch) ClearIntent(); }
        finally { scanning=false; }
    }

    private async Task DeliverCommand(ClassicWindows.Intent intent,Person target,LocalFile? selectedFile)
    {
        if (account==null || current?.IsVault!=false || classicHint==null || classicJob!=null || !commandMode) return;
        var client=account;
        string room=current.Id;
        var senderId=me.Id;
        var window=classicWindow;
        var hint=classicHint;
        var cmd=intent.Command;
        using var job=new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var ct=job.Token;
        classicJob=job;
        ShowClassicOptions();
        bool sending=false;
        ClassicWindows.TemporaryCopy? temp=null;
        string who=Display(target);
        async Task Validate()
        {
            ct.ThrowIfCancellationRequested();
            var history=await client.Read(room,ct:ct);
            if (cmd.Kind==CommandKind.Task && history.Settings?.Permissions is not { Direct: true, Ai: true })
                throw new ChatError(L.Pick("Проверьте права на личные сообщения и задания ИИ.",
                    "Check your permission to send private messages and AI tasks."));
            if (cmd.Resolve(history.Members,senderId)!=target || !await Task.Run(()=>ClassicWindows.StillCurrent(window,intent),ct))
                throw new ChatError(L.Pick("Изменился получатель или диалог. Отправка отменена.","Recipient or conversation changed. Cancelled."));
            ct.ThrowIfCancellationRequested();
            if (classicJob!=job || closed || client!=account || current?.Id!=room || window!=classicWindow ||
                !commandMode || classicAttachment!=selectedFile) throw new OperationCanceledException();
        }
        try
        {
            hint.Text=L.Pick("Проверяю адресата · ","Checking recipient · ")+who;
            await Validate();
            string text="";
            LocalFile? file=null;
            Attachment? remote=null;
            switch(cmd.Kind)
            {
                case CommandKind.Task:
                    // This command is text-only. A file selected on the panel is never implicitly shared.
                    text=cmd.TaskText();
                    break;
                case CommandKind.Message:
                    text=cmd.Payload;
                    break;
                case CommandKind.ThisFile:
                case CommandKind.NamedFile:
                    if(selectedFile!=null)
                    {
                        if(cmd.Kind==CommandKind.NamedFile && !string.Equals(selectedFile.Name,cmd.Payload,StringComparison.OrdinalIgnoreCase))
                            throw new ChatError(L.Pick("Имя в команде отличается от выбранного файла.","The filename does not match your selection."));
                        file=selectedFile;
                    }
                    else if(intent.Previous.File is { } card)
                    {
                        hint.Text=L.Pick("Получаю из Classic · ","Getting from Classic · ")+Short(card.Name,58);
                        temp=new();
                        file=await ClassicWindows.Fetch(window,intent.Request,card,temp,ct);
                    }
                    else if (cmd.Kind==CommandKind.NamedFile)
                        remote=await client.ClassicFile(cmd.Payload,ct);
                    else throw new ChatError(L.Pick("Укажите файл на панели.","Choose a file on the panel."));
                    break;
                case CommandKind.LastAnswer:
                    text=intent.Previous.Text ?? throw new ChatError(L.Pick("Нет готового ответа.","No completed answer."));
                    ClassicCommand.CheckAnswer(text);
                    break;
                case CommandKind.NextAnswer:
                case CommandKind.NextAnswerFile:
                    hint.Text=L.Pick("Жду ответа для ","Waiting for the answer for ")+who;
                    job.CancelAfter(Timeout.InfiniteTimeSpan);
                    text=await ClassicWindows.Wait(window,intent.Request,ct);
                    ClassicCommand.CheckAnswer(text);
                    if(cmd.Kind==CommandKind.NextAnswerFile)
                    {
                        temp=new();
                        string path=temp.For(L.Pick("Ответ Classic.txt","Classic answer.txt"));
                        await using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            await stream.WriteAsync(Encoding.UTF8.GetBytes(text),ct);
                        file=new(path);
                        text="";
                    }
                    break;
                default: return;
            }
            if (text.Length>AgentExecution.TextLimit || text.Contains('\0')) throw new ChatError(L.Pick("Предел текста — 12 000 знаков.","Text is limited to 12,000 characters."));
            await Validate();
            job.CancelAfter(Timeout.InfiniteTimeSpan);
            var id=Guid.NewGuid();
            sending=true;
            hint.Text=L.Pick("Отправляю лично · ","Sending privately to ")+who;
            var progress=new Progress<TransferStep>(s=>{
                if (classicJob==job && sending && file!=null && !s.Committing)
                    hint.Text=who+" · "+Bytes(s.Done)+" / "+Bytes(file.Size);
            });
            var sent=remote==null
                ? await client.SendFromClassic(room,target.Id,text,file,id,((IProgress<TransferStep>)progress).Report,ct)
                : await client.ForwardClassic(room,target.Id,remote,id,ct);
            if (sent.SenderId!=senderId || sent.RecipientId!=target.Id || sent.Source!="ai" || string.IsNullOrEmpty(sent.Id) ||
                cmd.Kind==CommandKind.Task && (sent.Text!=text || sent.File!=null) ||
                file!=null && (sent.File?.Name!=file.Name || sent.File.Size!=file.Size))
                throw new ChatError(L.Pick("Нет подтверждения доставки. Проверьте историю.","No delivery receipt. Check chat history."));
            sending=false;
            if(classicJob!=job || room!=current?.Id || client!=account) return;
            if(file!=null && file==selectedFile) classicAttachment=null;
            hint.Text=L.Pick("Отправлено лично · ","Sent privately to ")+who+(sent.File==null?"":"\n"+Short(sent.File.Name,60));
            ShowNotice(hint.Text);
        }
        catch(ChatError ex) { hint.Text=ex.Message; }
        catch(Exception ex)
        {
            hint.Text=sending ? L.Pick("Проверьте доставку в истории чата.","Check delivery in chat history.") :
                ex is OperationCanceledException ? L.Pick("Отправка отменена.","Send cancelled.") :
                L.Pick("Не удалось получить данные. Ничего не отправлено.","Could not retrieve the data. Nothing was sent.");
        }
        finally
        {
            temp?.Dispose();
            if (classicJob==job) {classicJob=null; ShowClassicOptions();}
        }
    }
}
