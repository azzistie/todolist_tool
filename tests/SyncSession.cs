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
