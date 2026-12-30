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

    static void CheckTipMarks(string original)
    {
        Map doc = Json.Deserialize<Map>(original);
        doc["tip"] = "甲\U0001F4DD乙"; // Four UTF-16 units.
        string plain = Json.Serialize(doc);
        int[][] marks = { new[] { 0, 1, 1 }, new[] { 1, 3, 16 }, new[] { 3, 4, 6 } };
        doc["tipMarks"] = marks;
        string local = Json.Serialize(doc);
        Request(new { op = "write", expected = original, text = local });
        if ((string)Request(new { op = "read" })["text"] != local)
            throw new Exception("Tip highlight arrays changed");

        string escaped = local.Replace("[", "\\[").Replace("]", "\\]");
        Youdao.Note = escaped;
        Map recovered = Request(new { op = "read" });
        if ((string)recovered["raw"] != escaped || (string)recovered["text"] != local)
            throw new Exception("Tip highlight bracket recovery failed");
        doc["tipMarks"] = Json.Serialize(marks);
        string wire = Json.Serialize(doc).Replace("[", "\\u005b").Replace("]", "\\u005d");
        Request(new { op = "write", expected = escaped, text = wire });
        if ((string)Request(new { op = "read" })["text"] != wire)
            throw new Exception("Escaped tip highlight ranges changed");

        foreach (object bad in new object[] {
            null, false, 23, new Map(), new int[0][], "[]", "bad", "[[0,1]]",
            "[[0,1.5,1]]", "[[-1,1,1]]", "[[2,2,1]]", "[[0,5,1]]",
            "[[0,2,1],[1,4,2]]", "[[0,1,7]]", "[[0,1,17]]", "[[0,1,\"3\"]]"
        }) {
            doc["tipMarks"] = bad;
            Request(new { op = "write", expected = wire, text = Json.Serialize(doc) }, "format");
        }
        doc["tipMarks"] = marks;
        doc["tip"] = "";
        Request(new { op = "write", expected = wire, text = Json.Serialize(doc) }, "format");
        doc.Remove("tip");
        Request(new { op = "write", expected = wire, text = Json.Serialize(doc) }, "format");
        if (Youdao.Note != wire) throw new Exception("Invalid tip highlights overwrote the note");
        Youdao.Note = Json.Serialize(doc);
        Request(new { op = "read" }, "format");
        Youdao.Note = wire;
        Request(new { op = "write", expected = wire, text = plain });
        if (Youdao.Note != plain) throw new Exception("Removing colors changed the tip");
        Request(new { op = "write", expected = plain, text = original });
    }

    static void CheckSizes(string original)
    {
        // An empty tip can have a custom size, even on just one axis.
        Map doc = Json.Deserialize<Map>(original);
        string current = original;
        foreach (object size in new object[] {
            new { width = 763.5 }, new { height = 100000 }, new { width = 800, height = 430.125 }
        }) {
            doc["tipSize"] = size;
            string text = Json.Serialize(doc);
            Request(new { op = "write", expected = current, text });
            if ((string)Request(new { op = "read" })["text"] != text)
                throw new Exception("Tip size changed on round trip");
            current = text;
        }

        foreach (object bad in new object[] {
            null, 42, "large", new Map(), new int[0], new { width = 0 },
            new { height = -1 }, new { width = 100000.1 }, new { width = "500" },
            new { height = true }, new { width = new[] { 500 } }, new { height = (object)null },
            new { width = 400, other = 10 }, new { width = 400, height = false }
        }) {
            doc["tipSize"] = bad;
            Request(new { op = "write", expected = current, text = Json.Serialize(doc) }, "format");
        }
        if (Youdao.Note != current) throw new Exception("Invalid tip size overwrote the note");
        Youdao.Note = Json.Serialize(doc);
        Request(new { op = "read" }, "format");
        Youdao.Note = current;

        doc["tipSize"] = new { width = 640, height = 420 };
        doc["tip"] = "便签";
        doc["tipMarks"] = "[[0,2,1]]";
        doc["columnWidths"] = new Map { { "2026-01-01", 212 }, { "2026-01-02", "full" } };
        doc["rowScales"] = new { goal = 0.8, run = 1.2, detail = 1.75 };
        string sized = Json.Serialize(doc);
        Request(new { op = "write", expected = current, text = sized });
        if ((string)Request(new { op = "read" })["text"] != sized)
            throw new Exception("Sizes changed on round trip");
        doc["columnWidths"] = new Map { { "2026-02-29", "full" } };
        Request(new { op = "write", expected = sized, text = Json.Serialize(doc) }, "format");
        doc.Remove("columnWidths");
        doc["rowScales"] = new { unknown = 1.2 };
        Request(new { op = "write", expected = sized, text = Json.Serialize(doc) }, "format");
        if (Youdao.Note != sized) throw new Exception("Invalid table size overwrote the note");
        doc.Remove("rowScales");
        doc.Remove("tipSize");
        string reset = Json.Serialize(doc);
        Request(new { op = "write", expected = sized, text = reset });
        if ((string)Request(new { op = "read" })["text"] != reset)
            throw new Exception("Resetting size changed tip text or colors");
        Request(new { op = "write", expected = reset, text = original });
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
        CheckTipMarks(text);
        CheckSizes(text);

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
