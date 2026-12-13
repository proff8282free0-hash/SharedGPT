using System;
using System.IO;
using System.Globalization;
using System.Threading;
using System.Collections.Generic;
using Json = System.Collections.Generic.Dictionary<string, object>;

// Keep one choice for the whole call, including the STA confirmation thread.
// Re-read on the next request so a running Codex connection follows the app.
internal static class L
{
    static readonly AsyncLocal<bool> language = new AsyncLocal<bool>();
    internal static bool English { get { return language.Value; } }
    internal static string Pick(string ru, string en) { return English ? en : ru; }

    internal static void Refresh(string session)
    {
        language.Value = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ru";
        try
        {
            var file = new FileInfo(Path.Combine(Path.GetDirectoryName(session), "language.txt"));
            if (!file.Exists || file.Length > 32 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return;
            string choice = File.ReadAllText(file.FullName).Trim().ToLowerInvariant();
            if (choice == "en" || choice == "ru") language.Value = choice == "en";
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static partial class Bridge
{
    static object Resource(string name)
    {
        using (var reader = new StreamReader(typeof(Bridge).Assembly.GetManifestResourceStream(name)))
            return Serializer.DeserializeObject(reader.ReadToEnd());
    }

    // Only display text is translated. Input names, types, limits and
    // annotations remain the ones embedded from the original declarations.
    static List<object> Tools()
    {
        var tools = new List<object>((object[])Resource("tools.json"));
        tools.Add(Resource("local.json"));
        if (!L.English) return tools;
        var labels = (Json)Resource("tools.en.json");
        foreach (Json tool in tools)
        {
            var fields = Get(labels, (string)tool["name"]) as Json;
            if (fields == null) continue;
            tool["title"] = fields["title"];
            tool["description"] = fields["description"];
            TranslateFields((Json)tool["inputSchema"], fields, "");
        }
        return tools;
    }

    static void TranslateFields(Json schema, Json fields, string prefix)
    {
        var props = Get(schema, "properties") as Json;
        if (props == null) return;
        foreach (var pair in props)
        {
            var field = (Json)pair.Value;
            string key = prefix + pair.Key;
            if (fields.ContainsKey(key)) field["description"] = fields[key];
            TranslateFields(field, fields, key + ".");
        }
    }

    static void TranslateRoom(Json room)
    {
        if (L.English && true.Equals(Get(room, "isVault"))) room["name"] = "AI Files";
    }
}
