// Use the real Host and Cloud with an offline Youdao client and a temporary directory.
using System;
using System.IO;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

sealed class Youdao : IDisposable
{
    public sealed class Failure : Exception
    {
        public readonly string Code;
        public Failure(string code) : base(code) { Code = code; }
    }

    public static string AcceptedKey = Guid.NewGuid().ToString("N");
    public static bool Offline;
    public static string Note = "{\"format\":\"dayfold-v2\",\"days\":{}}";

    public Youdao(string key)
    {
        if (key != AcceptedKey) throw new Failure("auth");
    }

    public string Read(string id)
    {
        if (Offline) throw new Failure("network");
        return Note;
    }
    public void CheckWriteSchema(string id) {}
    public void Write(string id, string text) { Note = text; }
    public void Dispose() {}
}

static class SyncSession
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    static Map Request(object request, string expectedError = null)
    {
        string result = Cloud.Handle(Json.Serialize(request));
        if (result.Contains(Youdao.AcceptedKey)) throw new Exception("API key in reply");
        Map response = Json.Deserialize<Map>(result);
        if ((bool)response["ok"] != (expectedError == null) ||
            (expectedError != null && (string)response["code"] != expectedError))
            throw new Exception("Unexpected Cloud response, expected " + (expectedError ?? "success"));
        return response;
    }

    static void CheckStatus(bool connected)
    {
        foreach (string op in new[] { "status", "ping" })
            if ((bool)Request(new { op })["connected"] != connected)
                throw new Exception(op + " returned incorrect connection state");
    }

    static void CheckTip(string original)
    {
        // A legacy note gains a plain-text tip without changing any daily rows.
        Map doc = Json.Deserialize<Map>(original);
        doc["tip"] = "第一行\n* 目标 [1]，保留反斜杠 \\*";
        string text = Json.Serialize(doc);
        Request(new { op = "write", expected = original, text });
        if ((string)Request(new { op = "read" })["text"] != text)
            throw new Exception("Tip round trip changed the note");

        // Recover a Markdown escape while keeping the exact source for conditional writes.
        string escaped = text.Replace("* 目标", "\\* 目标");
        Youdao.Note = escaped;
        Map recovered = Request(new { op = "read" });
        if ((string)recovered["raw"] != escaped || (string)recovered["text"] != text)
            throw new Exception("Tip Markdown escape recovery failed");
        doc["created"] = "2026-01-01T00:00:00Z";
        doc["tip"] = "";
        string cleared = Json.Serialize(doc);
        Request(new { op = "write", expected = escaped, text = cleared });
        if (Youdao.Note != cleared) throw new Exception("Clearing the tip failed");

        foreach (object invalid in new object[] { null, 42, new string[0], new Map() }) {
            doc["tip"] = invalid;
            Request(new { op = "write", expected = cleared, text = Json.Serialize(doc) }, "format");
        }
        doc["tip"] = "valid";
        doc["unexpected"] = "extra";
        Request(new { op = "write", expected = cleared, text = Json.Serialize(doc) }, "format");
        if (Youdao.Note != cleared) throw new Exception("Invalid data overwrote the note");
        Youdao.Note = Json.Serialize(new { format = "dayfold-v2", days = new Map(), tip = 42 });
        Request(new { op = "read" }, "format");
        Youdao.Note = cleared;
        Request(new { op = "write", expected = cleared, text = original });
    }

    static void CheckLegacyCleanup()
    {
        string root = Path.Combine(Path.GetTempPath(), "todolist-legacy-" + Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(root, "DayfoldYoudao");
        string legacy = Path.Combine(dir, Cloud.Note + ".key");
        string unrelated = Path.Combine(dir, "unrelated.key");
        Host.RemoveLegacyKey(root);
        if (Directory.Exists(root)) throw new Exception("Cleanup created an application directory");
        Directory.CreateDirectory(dir);
        try {
            File.WriteAllText(legacy, "invalid test data");
            File.WriteAllText(unrelated, "keep");
            // Allow deletion, but deny any attempt to read the old credential.
            using (File.Open(legacy, FileMode.Open, FileAccess.Write, FileShare.Delete))
                Host.RemoveLegacyKey(root);
            Host.RemoveLegacyKey(root);
            if (File.Exists(legacy) || File.ReadAllText(unrelated) != "keep")
                throw new Exception("Legacy cleanup affected the wrong file");
        } finally {
            File.Delete(legacy);
            File.Delete(unrelated);
            Directory.Delete(dir);
            Directory.Delete(root);
        }
    }

    static void Main(string[] args)
    {
        if ((bool)Request(new { op = "ping" })["prompt"] ||
            !(bool)Request(new { op = "status" })["prompt"] ||
            (bool)Request(new { op = "status" })["prompt"])
            throw new Exception("Only the first page of a new process should prompt for a key");
        CheckStatus(false);
        Request(new { op = "read" }, "auth");
        if (args.Length != 0) return; // A fresh process must not inherit the previous key.
        CheckLegacyCleanup();

        Request(new { op = "connect", key = "invalid" }, "auth");
        CheckStatus(false);
        Youdao.Offline = true;
        Request(new { op = "connect", key = Youdao.AcceptedKey }, "network");
        CheckStatus(false);
        Youdao.Offline = false;
        Request(new { op = "connect", key = Youdao.AcceptedKey });
        CheckStatus(true);
        // Another tab entering a bad replacement must not unlink this session.
        Request(new { op = "connect", key = "invalid" }, "auth");
        CheckStatus(true);
        Youdao.Offline = true;
        Request(new { op = "read" }, "network");
        CheckStatus(true);
        Youdao.Offline = false;
        string original = (string)Request(new { op = "read" })["text"];
        string text = "{\"format\":\"dayfold-v2\",\"days\":{\"2026-01-01\":{\"goal\":\"a\",\"run\":\"\",\"detail\":\"\"}}}";
        Request(new { op = "write", expected = original, text });
        if ((string)Request(new { op = "read" })["text"] != text) throw new Exception("Write failed");
        CheckTip(text);

        Request(new { op = "logout" });
        CheckStatus(false);
        Request(new { op = "read" }, "auth");
        Youdao.AcceptedKey = Guid.NewGuid().ToString("N");
        Request(new { op = "connect", key = Youdao.AcceptedKey });
        CheckStatus(true);
        // A revoked key is different from a transient network failure.
        Youdao.AcceptedKey = Guid.NewGuid().ToString("N");
        Request(new { op = "read" }, "auth");
        CheckStatus(false);
        Request(new { op = "connect", key = Youdao.AcceptedKey });
        CheckStatus(true);
        Cloud.ClearSession();
        CheckStatus(false);
        Request(new { op = "read" }, "auth");
        // Also exercise a process exit without an explicit logout.
        Request(new { op = "connect", key = Youdao.AcceptedKey });
    }
}
