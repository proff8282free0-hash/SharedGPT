using System;
using System.IO;
using System.Drawing;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using Json = System.Collections.Generic.Dictionary<string, object>;

internal static partial class Bridge
{
    // One foreground request per stdio session. Returning progress keeps the
    // individual MCP calls short even if the transfer takes several minutes.
    private sealed class Job
    {
        internal Thread Worker;
        internal string Fingerprint, Failure;
        internal volatile string State = "waiting_confirmation";
        internal volatile int Part, Count;
        internal Json Result;
    }
    static Job current;

    static object LocalSend(HttpClient http, string session, Json args)
    {
        Only(args, "path", "roomId", "recipientId", "requestId", "text");
        CheckDelivery(args);
        string path = Required(args, "path");
        string token = Token(session);
        string key;
        using (var hash = SHA256.Create())
            key = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(Serializer.Serialize(
                new[] { token, path, args["roomId"], args["recipientId"], args["requestId"], args["text"] }))));
        var job = current;
        if (job == null || job.Fingerprint != key)
        {
            if (job != null && job.Worker.IsAlive) throw new Problem(L.Pick("Уже идёт другая передача. Дождитесь её завершения.", "Another transfer is in progress. Wait for it to finish."));
            job = current = new Job { Fingerprint = key };
            job.Worker = new Thread(() =>
            {
                try { job.Result = SendFromDisk(http, session, token, path, args, job); }
                catch (Problem e) { job.Failure = e.Message; }
                catch (OperationCanceledException)
                {
                    job.Failure = L.Pick("Сервер не ответил вовремя. Подтверждено частей " + job.Part + " из " + job.Count +
                        ". При повторе сохраните requestId.", "The server timed out. Parts confirmed " + job.Part + " of " +
                        job.Count + ". Reuse the same requestId when retrying.");
                }
                catch { job.Failure = L.Pick("Не удалось передать файл. Проверьте путь и соединение. При повторе сохраните requestId.", "The transfer failed. Check the file path and connection. Reuse the same requestId when retrying."); }
            });
            job.Worker.IsBackground = true;
            job.Worker.SetApartmentState(ApartmentState.STA);
            job.Worker.Start();
        }
        if (!job.Worker.Join(12000))
            return new { status = job.State, uploadedParts = job.Part, parts = job.Count, requestId = args["requestId"] };
        if (job.Failure != null)
        {
            current = null;
            throw new Problem(job.Failure);
        }
        return job.Result;
    }

    static Json Find(Json response, string field, string id)
    {
        foreach (var item in (object[])response[field])
            if ((string)Get(item as Json, "id") == id) return (Json)item;
        throw new Problem(L.Pick("Чат или адресат не найден. Обновите список участников.", "Chat or recipient not found. Refresh the member list."));
    }

    static Json SendFromDisk(HttpClient http, string session, string token, string path, Json args, Job job)
    {
        string roomId = Required(args, "roomId"), recipientId = Required(args, "recipientId");
        var home = Post(http, session, new { action = "home" }, token);
        var me = (Json)home["me"];
        var room = Find(home, "rooms", roomId);
        TranslateRoom(room);
        if (recipientId == (string)me["id"]) throw Invalid();
        var roster = Post(http, session, new { action = "members", roomId }, token);
        string to;
        if (true.Equals(Get(room, "isVault")))
        {
            string owner = Required(me, "id");
            if (recipientId != "@all" || Required(room, "ownerId") != owner ||
                ((object[])roster["members"]).Length != 1) throw Invalid();
            Find(roster, "members", owner);
            to = L.Pick("Только вам в личной папке", "Only you, in your private folder");
        }
        else to = recipientId == "@all" ? L.Pick("ВСЕМ участникам чата, в том числе будущим", "ALL chat members, including anyone who joins later") :
            Describe(Find(roster, "members", recipientId));
        using (var file = LockedFile(path))
        {
            var size = file.Length;
            var text = (string)args["text"];
            if (size < 1 || size > MaxFile) throw new Problem(L.Pick("Выберите непустой файл размером до 4 ГиБ.", "Choose a nonempty file up to 4 GiB."));
            job.Count = (int)((size + PartSize - 1) / PartSize);
            if (!Confirm(Describe(me), Describe(room), to, path, size, text))
                throw new Problem(L.Pick("Отправка не подтверждена владельцем. Не повторяйте её без новой просьбы.", "The owner did not approve this transfer. Do not retry unless they ask again."));
            job.State = "uploading";
            var started = PostTransfer(http, session, new { action = "assistantTransfer", transfer = new {
                action = "start", roomId, recipientId, requestId = args["requestId"], text, name = Path.GetFileName(path), size
            } }, token);
            if (started.ContainsKey("message")) return started;
            string uploadId = Required(started, "uploadId");
            if (Number(started, "partSize", PartSize) != PartSize) throw Invalid();

            byte[] buffer = new byte[Math.Min((long)PartSize, size)];
            for (int index = 1; index <= job.Count; index++)
            {
                if (Token(session) != token) throw new Problem(Login);
                int length = (int)Math.Min(PartSize, size - file.Position);
                if (length != buffer.Length) buffer = new byte[length];
                for (int offset = 0; offset < length;)
                {
                    int read = file.Read(buffer, offset, length - offset);
                    if (read == 0) throw new EndOfStreamException();
                    offset += read;
                }
                var reply = PostTransfer(http, session, buffer, token, uploadId, index);
                if (!true.Equals(Get(reply, "ok"))) throw Invalid();
                job.Part = index;
            }
            return PostTransfer(http, session, new { action = "assistantTransfer", transfer = new { action = "complete", uploadId } }, token);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll")]
    static extern uint GetFileType(SafeFileHandle h);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
    [StructLayout(LayoutKind.Sequential)]
    struct Info
    {
        public uint Attributes, CreatedLo, CreatedHi, AccessLo, AccessHi, WrittenLo, WrittenHi;
        public uint Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo;
    }

    // Open once, deny writes/deletes, verify the resolved handle and use only
    // that handle after consent. No directory listing and no reads of file data here.
    static FileStream LockedFile(string path)
    {
        var denied = new Problem(L.Pick("Выберите обычный локальный файл на диске компьютера. Ссылки и сетевые пути запрещены.", "Choose a regular file on this computer. Links and network paths are not supported."));
        if (!Regex.IsMatch(path, @"\A[A-Za-z]:\\[^:/*?""<>|\p{Cc}\p{Cf}]+\z") ||
            !String.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed ||
            path.StartsWith(Path.GetDirectoryName(Session) + "\\", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Length > 180) throw denied;
        string cursor = path.Substring(0, 3);
        foreach (var name in path.Substring(3).Split('\\'))
        {
            if (name.Length == 0 || name.EndsWith(" ") || name.EndsWith(".") ||
                Regex.IsMatch(name, @"^(CON(IN\$|OUT\$)?|PRN|AUX|NUL|CLOCK\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase)) throw denied;
            cursor = Path.Combine(cursor, name);
            if ((File.GetAttributes(cursor) & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0) throw denied;
        }
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        try
        {
            var real = new StringBuilder(32768);
            var handle = file.SafeFileHandle;
            Info info;
            if (GetFileType(handle) != 1 || !GetFileInformationByHandle(handle, out info) || info.Links != 1 ||
                GetFinalPathNameByHandle(handle, real, (uint)real.Capacity, 0) == 0 ||
                !String.Equals(real.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase)) throw denied;
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    static string Describe(Json item)
    {
        // A user-chosen label cannot hide or reorder the verified identifier.
        string id = Required(item, "id");
        if (Regex.IsMatch(id, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]")) throw Invalid();
        return "ID " + id + "\r\n" + Regex.Replace(Required(item, "name"), @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]", " ");
    }

    static bool Confirm(string sender, string room, string to, string path, long size, string text)
    {
        if (!Environment.UserInteractive) return false;
        using (var dialog = new Form { Text = L.Pick("Общий чат GPT • Передача из Codex", "Shared GPT Chat • Send from Codex"), StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(704, 548), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
            MinimizeBox = false, AutoScaleMode = AutoScaleMode.Dpi, Font = new Font("Segoe UI", 10), BackColor = Color.White })
        using (var timer = new System.Windows.Forms.Timer { Interval = 120000 })
        {
            var heading = new Label { Text = L.Pick("Разрешить чтение и отправку файла?", "Allow Codex to read and send this file?"), Font = new Font("Segoe UI", 15, FontStyle.Bold),
                Left = 18, Top = 12, Width = 665, Height = 38 };
            dialog.Controls.Add(heading);
            int top = 60;
            Action<string,string,int> row = (label, value, height) =>
            {
                dialog.Controls.Add(new Label { Text = label, Left = 20, Top = top + 5, Width = 102, Height = 28 });
                dialog.Controls.Add(new TextBox { ReadOnly = true, Text = value, Left = 125, Top = top, Width = 558,
                    Height = height, Multiline = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White, TabStop = false });
                top += height + 10;
            };
            row(L.Pick("Отправитель", "Sender"), sender, 52);
            row(L.Pick("Чат", "Chat"), room, 52);
            row(L.Pick("Получатель", "Recipient"), to, 52);
            row(L.Pick("Файл", "File"), path, 59);
            row(L.Pick("Размер", "Size"), size.ToString("N0") + L.Pick(" байт", " bytes"), 32);
            row(L.Pick("Подпись", "Caption"), text.Length == 0 ? L.Pick("(без подписи)", "(no caption)") : text, 107);
            var cancel = new Button { Text = L.Pick("Отмена", "Cancel"), Left = 366, Top = 490, Width = 126, Height = 40, DialogResult = DialogResult.Cancel };
            var send = new Button { Name = "allow", Text = L.Pick("Отправить файл", "Send file"), Left = 504, Top = 490, Width = 180, Height = 40,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(83, 68, 208), ForeColor = Color.White, DialogResult = DialogResult.OK };
            dialog.Controls.Add(cancel);
            dialog.Controls.Add(send);
            dialog.CancelButton = cancel;
            dialog.ActiveControl = cancel;
            timer.Tick += (s,e) => dialog.Close();
            timer.Start();
            return dialog.ShowDialog() == DialogResult.OK;
        }
    }
}
