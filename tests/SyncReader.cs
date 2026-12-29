// Offline bridge for sync.test.cjs. Only run the two pure note parsers.
using System;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

static class SyncReader
{
    static void Main()
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        var read = typeof(Cloud).GetMethod("ReadText", flags);
        var valid = typeof(Cloud).GetMethod("Valid", flags);
        var json = new JavaScriptSerializer();
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        foreach (string raw in json.Deserialize<string[]>(Console.In.ReadToEnd()))
        {
            string text = (string)read.Invoke(null, new object[] { raw });
            bool ok = (bool)valid.Invoke(null, new object[] { text });
            Console.WriteLine(json.Serialize(new { ok, text }));
        }
    }
}
