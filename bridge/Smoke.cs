using System;
using System.IO;
using System.Net;
using System.Collections.Generic;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

// This test exercises the compiled bridge with a temporary DPAPI file and local Worker.
// Do not change the local-only transport. Production requests are never used by tests.
internal static class Smoke
{
    static readonly JavaScriptSerializer Wire = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
    static readonly string Run = Guid.NewGuid().ToString();
    static readonly string Profile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bridge-" + Run);
    static readonly string Session = Path.Combine(Profile, "session.dat");
    static readonly string Language = Path.Combine(Profile, "language.txt");
    static readonly string Alice = "alice-" + Run;
    static readonly string Bob = "bob-" + Run;
    static MethodInfo serve;
    static Uri Local;
    static HttpClient client;
    static string secret;
    static int checks = 0;
    static int binaryParts;
    const int PartSize = 5242880;
    sealed class LocalOnly : HttpClientHandler
    {
        public LocalOnly() { UseProxy = false; AllowAutoRedirect = false; UseCookies = false; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            if (req.RequestUri.AbsolutePath == "/api/files" && req.RequestUri.Query.StartsWith("?assistant=1&"))
            {
                int n = Interlocked.Increment(ref binaryParts);
                if (n == 1 && Environment.GetEnvironmentVariable("SHAREDGPT_TEST_SLOW_PART") == "1")
                {
                    if (token.WaitHandle.WaitOne(38000)) token.ThrowIfCancellationRequested();
                    Console.WriteLine("OK slow part held for 38 seconds on loopback");
                }
                req.RequestUri = new Uri(Local, "/api/files" + req.RequestUri.Query);
            }
            else if (req.RequestUri.AbsolutePath == "/api/chat") req.RequestUri = Local;
            else throw new InvalidOperationException();
            return base.SendAsync(req, token);
        }
    }

    sealed class Faults : HttpMessageHandler
    {
        internal readonly Queue<int> Responses = new Queue<int>();
        internal string Path, Query, ContentType, Content, Reply = "{\"ok\":true}", Error = "";
        internal bool ChangeSession;
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Calls++;
            if (req.Method != HttpMethod.Post || req.RequestUri.AbsolutePath != Path ||
                req.RequestUri.Query != Query || req.Content.Headers.ContentType.MediaType != ContentType ||
                Convert.ToBase64String(req.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()) != Content ||
                req.Headers.Authorization.Parameter != secret)
                throw new InvalidOperationException("Request changed or used the wrong transport");
            int status = Responses.Count == 0 ? 200 : Responses.Dequeue();
            if (ChangeSession)
                File.WriteAllBytes(Session, ProtectedData.Protect(Encoding.UTF8.GetBytes(new string('e', 64)), null, DataProtectionScope.CurrentUser));
            if (status == -1) throw new HttpRequestException("Simulated lost response");
            if (status == -2) throw new OperationCanceledException("Simulated timeout");
            if (status == -3) throw new IOException("Simulated truncated response");
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) {
                Content = new StringContent(status == 200 ? Reply : Wire.Serialize(new { error = Error }), Encoding.UTF8, "application/json")
            });
        }
    }

    static Faults PartFaults(string uploadId, int part, byte[] bytes, params int[] statuses)
    {
        var faults = new Faults {
            Path = "/api/files", Query = "?assistant=1&uploadId=" + uploadId + "&part=" + part,
            ContentType = "application/octet-stream", Content = Convert.ToBase64String(bytes),
            Error = "Загрузка уже обрабатывается. Повторите попытку."
        };
        foreach (int status in statuses) faults.Responses.Enqueue(status);
        return faults;
    }

    static Json WithFaults(string name, object args, Faults faults, int attempts, bool error = false)
    {
        using (client = new HttpClient(faults))
        {
            var result = Call(name, args, error);
            Check(faults.Calls == attempts, "bounded retry count");
            return result;
        }
    }

    static void TransportChecks(string productPath)
    {
        serve = Assembly.LoadFrom(System.IO.Path.GetFullPath(productPath)).GetType("Bridge").GetMethod("Serve", BindingFlags.NonPublic | BindingFlags.Static);
        Directory.CreateDirectory(Profile);
        secret = new string('d', 64);
        var protectedToken = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Session, protectedToken);
        try
        {
            string uploadId = Id();
            var bytes = new byte[PartSize];
            new Random(11).NextBytes(bytes);
            var part = new { action = "part", uploadId, part = 1, data = Convert.ToBase64String(bytes) };
            Check((bool)WithFaults("transfer_file", part, PartFaults(uploadId, 1, bytes, 500, -1, -3, 200), 4)["ok"],
                "binary part survives server error and lost response");
            byte[] tail = { 7, 8, 9 };
            var last = new { action = "part", uploadId, part = 2, data = Convert.ToBase64String(tail) };
            Check((bool)WithFaults("transfer_file", last, PartFaults(uploadId, 2, tail, -2, 409, 200), 3)["ok"],
                "tail, timeout and active server lease");
            foreach (int status in new[] {400, 401, 403, 404, 409, 413, 415, 422, 429})
            {
                var faults = PartFaults(uploadId, 2, tail, status);
                faults.Error = "Permanent failure";
                WithFaults("transfer_file", last, faults, 1, true);
            }
            WithFaults("transfer_file", last, PartFaults(uploadId, 2, tail, 500, 503, 504, 500, 502, 503, 504), 7, true);
            var changed = PartFaults(uploadId, 2, tail, 500, 200);
            changed.ChangeSession = true;
            WithFaults("transfer_file", last, changed, 1, true);
            File.WriteAllBytes(Session, protectedToken);
            var start = new { action = "start", roomId = Id(), recipientId = Bob, requestId = Id(), text = "", name = "test.bin", size = PartSize + 3 };
            var complete = new { action = "complete", uploadId };
            var startPayload = new { action = "assistantTransfer", transfer = start };
            var completePayload = new { action = "assistantTransfer", transfer = complete };
            var started = new Faults {
                Path = "/api/chat", Query = "", ContentType = "application/json",
                Content = Convert.ToBase64String(Encoding.UTF8.GetBytes(Wire.Serialize(startPayload))),
                Reply = Wire.Serialize(new { uploadId, partSize = PartSize })
            };
            started.Responses.Enqueue(-1);
            Check((string)WithFaults("transfer_file", start, started, 2)["uploadId"] == uploadId, "start replays same request id");
            string messageId = Id();
            var completed = new Faults {
                Path = "/api/chat", Query = "", ContentType = "application/json",
                Content = Convert.ToBase64String(Encoding.UTF8.GetBytes(Wire.Serialize(completePayload))),
                Reply = Wire.Serialize(new { message = new { id = messageId } })
            };
            completed.Responses.Enqueue(-1);
            Check((string)((Json)WithFaults("transfer_file", complete, completed, 2)["message"])["id"] == messageId, "complete replays same upload id");
            Console.WriteLine("OK. {0} checks. Binary transport, stable bytes, temporary/permanent failures, lost replies, session change.", checks);
        }
        finally
        {
            File.Delete(Session);
            File.Delete(Language);
            Directory.Delete(Profile);
        }
    }

    static void Check(bool ok, string step)
    {
        if (!ok) throw new Exception("Test failed: " + step);
        checks++;
    }

    static Json Post(string user, object data)
    {
        using (var req = new HttpRequestMessage(HttpMethod.Post, Local))
        {
            if (user != null)
            {
                req.Headers.Add("oai-authenticated-user-id", user);
                req.Headers.Add("oai-authenticated-user-email", user + "@example.invalid");
                req.Headers.Add("Origin", Local.GetLeftPart(UriPartial.Authority));
            }
            else if (secret != null) req.Headers.Add("Authorization", "Bearer " + secret);
            req.Content = new StringContent(Wire.Serialize(data), Encoding.UTF8, "application/json");
            using (var res = client.SendAsync(req).GetAwaiter().GetResult())
            {
                res.EnsureSuccessStatusCode();
                return Wire.Deserialize<Json>(res.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            }
        }
    }

    static string Request(string method, object parameters)
    {
        string request = Wire.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
        var output = new StringWriter();
        serve.Invoke(null, new object[] { new StringReader(request), output, Session, client });
        return output.ToString();
    }

    static void CheckLanguage()
    {
        var thread = Thread.CurrentThread;
        var original = thread.CurrentUICulture;
        try
        {
            thread.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");
            Check(Request("initialize", new {}).Contains("Общий чат GPT"), "Russian UI default");
            thread.CurrentUICulture = new System.Globalization.CultureInfo("fr-FR");
            Check(Request("initialize", new {}).Contains("Shared GPT Chat"), "English fallback");
            File.WriteAllText(Language, "ru");
            var ru = Request("tools/list", new {});
            Check(ru.Contains("Отправить файл с компьютера") && ru.Contains("Мои чаты"), "manual RU");
            thread.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");
            File.WriteAllText(Language, "en");
            var en = Request("tools/list", new {});
            Check(!System.Text.RegularExpressions.Regex.IsMatch(en, "[А-Яа-я]"), "all tool descriptions translated");
            Check(en.Contains("[SharedGPT:Help]") && ru.Contains("[SharedGPT:Help]"), "private help request description");
            foreach (string catalog in new[] { ru, en })
            {
                Check(catalog.Contains("\"taskEngine\"") && catalog.Contains("\"enum\":[\"Codex\",\"Classic\"]"),
                    "task engine choices");
                Check(catalog.Contains("taskStatus") && catalog.Contains("taskReplyTo"), "task tracking fields");
            }
            foreach (string name in new[] {"list_chats","list_members","read_messages","download_file","send_message","transfer_file","send_local_file"})
                Check(en.Contains("\"name\":\"" + name + "\"") && ru.Contains("\"name\":\"" + name + "\""), "same tool " + name);
            Check(Request("tools/call", new { name = "list_chats" }).Contains("sign in"), "English sign-in prompt");
        }
        finally { thread.CurrentUICulture = original; }
    }

    static Json Call(string name, object args, bool deny = false)
    {
        var values = Request("tools/call", new { name, arguments = args });
        Check(secret == null || !values.Contains(secret), "token not returned");
        var result = (Json)Wire.Deserialize<Json>(values)["result"];
        string text = (string)((Json)((System.Collections.IList)result["content"])[0])["text"];
        Check((bool)result["isError"] == deny, "call " + name + (deny ? "" : " " + text.Substring(0, Math.Min(120, text.Length))));
        return deny ? null : Wire.Deserialize<Json>(text);
    }

    static string Id() { return Guid.NewGuid().ToString(); }
    static void PrivateTasks(string roomId)
    {
        const string text = "Ответь только ОК";
        foreach (object engine in new object[] { null, false, 1, "", " ", "codex", "Other", "Classic\n" })
            Call("send_message", new { roomId, recipientId = Bob, requestId = Id(), taskEngine = engine, text }, true);
        foreach (string taskEngine in new[] { "Codex", "Classic" })
        {
            string prefix = "[SharedGPT:" + taskEngine + "]\n";
            foreach (string to in new[] { Alice, "@all", Bob + " ", "unknown-" + Run })
                Call("send_message", new { roomId, recipientId = to, requestId = Id(), taskEngine, text }, true);
            foreach (string invalid in new[] { "\r\n ", "\uFEFF", "Hello\u202e", prefix + text,
                "Example [sharedgpt:Help]", "[SharedGPT:Classic]\nText", new string('a', 12001 - prefix.Length) })
                Call("send_message", new { roomId, recipientId = Bob, requestId = Id(), taskEngine, text = invalid }, true);
            Call("send_message", new { roomId, recipientId = Bob, requestId = Id(), taskEngine, text,
                file = new { name = "test.txt", text } }, true);
            Call("send_message", new { roomId, recipientId = Bob, requestId = Id(), taskEngine, text, fileId = Id() }, true);

            var args = new { roomId, recipientId = Bob, requestId = Id(), taskEngine, text };
            Json sent = (Json)Call("send_message", args)["message"];
            Check((string)sent["senderId"] == Alice && (string)sent["recipientId"] == Bob &&
                (string)sent["source"] == "ai" && (string)sent["text"] == prefix + text && sent["file"] == null,
                "Codex MCP to " + taskEngine);
            string id = (string)sent["id"];
            Check((string)((Json)Call("send_message", args)["message"])["id"] == id, "task retry");
            var legacy = new { roomId, recipientId = Bob, requestId = args.requestId, text = prefix + text };
            Check((string)((Json)Call("send_message", legacy)["message"])["id"] == id, "legacy marker retry");
            foreach (Json view in new[] { Call("read_messages", new { roomId }), Post(Bob, new { action = "history", roomId }) })
            {
                int count = 0;
                foreach (Json message in (System.Collections.IList)view["messages"])
                    if ((string)message["id"] == id && (string)message["text"] == prefix + text &&
                        (string)message["taskStatus"] == "sent") count++;
                Check(count == 1, "unique private task visible with status");
            }
            var edge = new { roomId, recipientId = Bob, requestId = Id(), taskEngine, text = new string('a', 12000 - prefix.Length) };
            Check(((string)((Json)Call("send_message", edge)["message"])["text"]).Length == 12000, "task text limit");
        }
    }

    static void Transfer(string roomId)
    {
        string vaultId = (string)((Json)Post(Alice, new { action = "vault" })["room"])["id"];
        var home = Wire.Serialize(Call("list_chats", new {}));
        Check(home.Contains("AI Files") && home.Contains("Проверка Codex"), "translate only built-in room");
        var max = new { action = "start", roomId, recipientId = Bob, requestId = Id(), text = "", name = "max.bin", size = 4294967296L };
        var stop = Call("transfer_file", max);
        Call("transfer_file", new { action = "abort", uploadId = stop["uploadId"] });
        Call("transfer_file", new { action = "start", roomId, recipientId = Bob, requestId = Id(), text = "", name = "big.bin", size = 4294967297L }, true);
        var start = new { action = "start", roomId = vaultId, recipientId = "@all", requestId = Id(), text = "", name = "vault.bin", size = PartSize + 3 };
        var uploadId = Call("transfer_file", start)["uploadId"];
        Check((int)Call("transfer_file", start)["partSize"] == PartSize, "multipart retry");
        var bytes = new byte[PartSize];
        bytes[0] = 18;
        bytes[PartSize - 1] = 26;
        var data = Convert.ToBase64String(bytes);
        Call("transfer_file", new { action = "part", uploadId, part = 1, data });
        Call("transfer_file", new { action = "part", uploadId, part = 2, data = "YWJj", recipientId = Bob }, true);
        Call("transfer_file", new { action = "part", uploadId, part = 2, data = "YWJj" });
        var file = (Json)((Json)Call("transfer_file", new { action = "complete", uploadId })["message"])["file"];
        string fileId = (string)file["id"];
        var meta = Call("download_file", new { fileId });
        Check((int)meta["size"] == PartSize + 3 && !meta.ContainsKey("data"), "vault > 5 MiB metadata");
        Check(((string)meta["hint"]).Contains("Forward"), "English metadata hint");
        var forward = new { roomId, recipientId = Bob, requestId = Id(), text = "", fileId };
        var sent = (Json)Call("send_message", forward)["message"];
        string freshId = (string)((Json)sent["file"])["id"];
        Check(freshId != fileId && (string)sent["recipientId"] == Bob && (string)sent["source"] == "ai", "forward new identity");
        Check((string)Call("download_file", new { fileId = freshId, part = 1 })["data"] == data, "forward part 1");
        Check((string)Call("download_file", new { fileId = freshId, part = 2 })["data"] == "YWJj", "forward part 2");
    }

    // Drive only this test process's WinForms dialog, using a generated file
    // and loopback identities. The production assembly has no bypass flag.
    static Json WithDialog(object args, string path, bool approve, bool vault = false, bool english = false)
    {
        File.WriteAllText(Language, english ? "en" : "ru");
        var pending = Task.Run(() => Call("send_local_file", args, !approve));
        for (int i = 0; i < 250 && !pending.IsCompleted; i++)
        {
            Thread.Sleep(20);
            if (Application.OpenForms.Count == 0) continue;
            var form = Application.OpenForms[0];
            if (form == null || !form.IsHandleCreated) continue;
            form.Invoke((Action)(() =>
            {
                string details = "";
                foreach (Control box in form.Controls) details += box.Text + "\n";
                Check(form.Text.Contains(english ? "Shared GPT Chat" : "Общий чат GPT") &&
                    form.Controls["allow"].Text == (english ? "Send file" : "Отправить файл"), "confirmation language");
                Check(vault ? details.Contains(english ? "Only you, in your private folder" : "Только вам в личной папке") &&
                    details.Contains(english ? "AI Files" : "Файлы для ИИ") && !details.Contains(english ? "ALL chat" : "ВСЕМ") :
                    details.Contains(Bob) && details.Contains("Проверка Codex"), "verified destination");
                Check(details.Contains(path) &&
                    details.Contains("Локальная отправка") && details.Contains((PartSize + 4).ToString("N0")), "approval details");
                Check(form.AcceptButton == null && form.CancelButton != null && binaryParts == 0, "consent required");
                bool locked = false;
                try { using (File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) { } }
                catch (IOException) { locked = true; }
                Check(locked, "file locked against writes");
                if (approve || vault || english)
                {
                    using (var bitmap = new System.Drawing.Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                        bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, (vault ? "bridge-vault" : "bridge-consent") + (english ? "-en" : "") + ".png"));
                    }
                }
                if (approve) ((Button)form.Controls["allow"]).PerformClick();
                else form.Close();
            }));
            return pending.GetAwaiter().GetResult();
        }
        if (pending.IsCompleted) pending.GetAwaiter().GetResult();
        throw new Exception("No WinForms permission prompt.");
    }

    static void LocalFile(string roomId)
    {
        string path = Session + ".bin", text = "Локальная отправка";
        try
        {
            var bytes = new byte[PartSize + 4];
            new Random(2).NextBytes(bytes);
            File.WriteAllBytes(path, bytes);
            foreach (var bad in new [] { @"\\no-network\file", @"\\.\COM1", @"C:\NUL", path + ":ads" })
                Call("send_local_file", new { roomId, recipientId = Bob, requestId = Id(), text, path = bad }, true);
            Call("send_local_file", new { roomId, recipientId = "outsider", requestId = Id(), text, path }, true);
            var vaultId = (string)((Json)Post(Alice, new { action = "vault" })["room"])["id"];
            Call("send_local_file", new { roomId = vaultId, recipientId = Bob, requestId = Id(), text, path }, true);
            WithDialog(new { roomId = vaultId, recipientId = "@all", requestId = Id(), text, path }, path, false, true);
            WithDialog(new { roomId = vaultId, recipientId = "@all", requestId = Id(), text, path }, path, false, true, true);
            WithDialog(new { roomId, recipientId = Bob, requestId = Id(), text, path }, path, false, false, true);
            WithDialog(new { roomId, recipientId = Bob, requestId = Id(), text, path }, path, false);
            Check(binaryParts == 0 && !Wire.Serialize(Call("read_messages", new { roomId })).Contains(text), "cancel sends nothing");
            var args = new { roomId, recipientId = Bob, requestId = Id(), text, path };
            var result = WithDialog(args, path, true);
            for (int i = 0; result.ContainsKey("status") && i < 6; i++)
                result = Call("send_local_file", args);
            var sent = (Json)result["message"];
            Check((string)sent["source"] == "ai" && (string)sent["recipientId"] == Bob, "local private AI");
            Check((string)((Json)Call("send_local_file", args)["message"])["id"] == (string)sent["id"] && binaryParts == 2, "retry no duplicates");
            string fileId = (string)((Json)sent["file"])["id"];
            Check((string)Call("download_file", new { fileId, part = 1 })["data"] == Convert.ToBase64String(bytes, 0, PartSize), "local bytes");
            Check((string)Call("download_file", new { fileId, part = 2 })["data"] == Convert.ToBase64String(bytes, PartSize, 4), "local remaining bytes");
        }
        finally { File.Delete(path); }
    }

    public static void Main(string[] args)
    {
        if (args[0] == "--transport-only") { TransportChecks(args[1]); return; }
        int port = int.Parse(args[0]);
        if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException();
        Local = new Uri("http://127.0.0.1:" + port + "/api/chat");
        client = new HttpClient(new LocalOnly());
        serve = Assembly.LoadFrom(Path.GetFullPath(args[1])).GetType("Bridge").GetMethod("Serve", BindingFlags.NonPublic | BindingFlags.Static);
        var product = (HttpClient)serve.DeclaringType.GetField("Client", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        client.Timeout = product.Timeout;
        Check(client.Timeout >= TimeSpan.FromMinutes(3), "transport allows slow parts");
        var budget = serve.DeclaringType.GetMethod("RequestBudget", BindingFlags.NonPublic | BindingFlags.Static);
        Check((TimeSpan)budget.Invoke(null, new object[] { null }) == TimeSpan.FromSeconds(35), "short metadata deadline");
        Check((TimeSpan)budget.Invoke(null, new object[] { "local" }) == TimeSpan.FromMinutes(3), "long part deadline");
        Directory.CreateDirectory(Profile);
        try
        {
            CheckLanguage();
            Call("list_chats", new {}, true);
            string code = (string)Post(Alice, new { action = "issueCode" })["code"];
            secret = (string)Post(null, new { action = "redeem", code })["token"];
            var protectedToken = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Session, protectedToken);
            Check((string)((Json)Call("list_chats", new {})["me"])["id"] == Alice, "account");
            string roomId = (string)((Json)Post(Alice, new { action = "create", name = "Проверка Codex" })["room"])["id"];
            string url = (string)Post(Alice, new { action = "invite", roomId })["url"];
            Post(Bob, new { action = "join", token = url.Substring(url.LastIndexOf('=') + 1) });
            var roster = Call("list_members", new { roomId });
            Check(Wire.Serialize(roster).Contains(Bob), "member");
            string requestId = Guid.NewGuid().ToString();
            const string text = "Текст решения. ✓";
            Call("send_message", new { roomId, text, requestId }, true);
            Call("send_message", new { roomId, recipientId = Bob, text, requestId, file = new { name = "test.txt", data = "YQ==", text } }, true);
            Call("send_message", new { roomId, recipientId = Bob, requestId, text, file = new { name = @"C:\private.txt", text } }, true);
            Call("send_message", new { roomId, recipientId = Bob, text, requestId, action = "logout" }, true);
            var argsSend = new { roomId, recipientId = Bob, text, requestId, file = new { name = "решение.txt", text } };
            var sent = (Json)Call("send_message", argsSend)["message"];
            Check((string)sent["source"] == "ai" && (string)sent["recipientId"] == Bob, "private AI source");
            Check((string)((Json)Call("send_message", argsSend)["message"])["id"] == (string)sent["id"], "retry");
            var history = Call("read_messages", new { roomId });
            Check(!history.ContainsKey("members") && Wire.Serialize(history).Contains(text), "history");
            string fileId = (string)((Json)sent["file"])["id"];
            string fileData = (string)Call("download_file", new { fileId })["data"];
            Check(Encoding.UTF8.GetString(Convert.FromBase64String(fileData)) == text, "UTF-8");
            Check((string)Post(Bob, new { action = "download", fileId })["data"] == fileData, "recipient download");
            Check(!Call("download_file", new { fileId, metadataOnly = true }).ContainsKey("data"), "small metadata");
            Call("download_file", new { fileId, metadataOnly = true, part = 1 }, true);
            PrivateTasks(roomId);
            Transfer(roomId);
            binaryParts = 0;
            LocalFile(roomId);
            File.Delete(Session);
            Call("list_chats", new {}, true);
            File.WriteAllBytes(Session, protectedToken);
            Post(null, new { action = "logout" });
            Call("list_chats", new {}, true);
            Console.WriteLine("OK. {0} checks. EN/RU, DPAPI, chat, AI, UTF-8, vault forward, parts, local file, permission UI, retry, logout.", checks);
        }
        finally
        {
            File.Delete(Session);
            File.Delete(Language);
            Directory.Delete(Profile);
            client.Dispose();
        }
    }
}
