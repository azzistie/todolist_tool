using System;
using System.Net;
using System.Text;
using System.Security;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

static class Cloud
{
    // Never accept a destination from the browser or from an imported JSON file.
    internal const string Note="WEBe1a18cfde6071e9ce2f0bfa06c6aa4b4";
    static readonly object Gate=new object();
    // Status and ping only check for a session. All key access takes Gate.
    static volatile SecureString session;
    static int prompted;
    static Cloud(){ ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
    static JavaScriptSerializer JSON(){return new JavaScriptSerializer{MaxJsonLength=32*1024*1024,RecursionLimit=32};}
    static string Value(Map m, string k){
        object v;return m!=null && m.TryGetValue(k,out v)?v as string:null;
    }
    static string Fail(string code,string message){
        return JSON().Serialize(new{ok=false,code=code,message=message});
    }
    // The HTTP client requires a string for the header. Keep the long-lived
    // copy in process memory and free the temporary BSTR on every request.
    static string SessionKey(){
        if(session==null)return null;
        IntPtr p=Marshal.SecureStringToBSTR(session);
        try{return Marshal.PtrToStringBSTR(p);}
        finally{Marshal.ZeroFreeBSTR(p);}
    }
    static void BeginSession(string key){
        var next=new SecureString();
        try{
            foreach(char c in key)next.AppendChar(c);
            next.MakeReadOnly();
        }catch{next.Dispose();throw;}
        var old=session;
        session=next;
        if(old!=null)old.Dispose();
    }
    internal static void ClearSession(){
        lock(Gate){
            var old=session;
            session=null;
            if(old!=null)old.Dispose();
        }
    }
    // Textarea offsets and string.Length both count UTF-16 code units.
    static bool ValidRanges(string text,object value){
        if(String.IsNullOrEmpty(text))return false;
        // Cloud notes use a JSON string so the brackets can be Unicode
        // escapes. Local backups and older notes use actual arrays.
        string encoded=value as string;
        object[] ranges=(encoded==null?value:JSON().DeserializeObject(encoded)) as object[];
        if(ranges==null||ranges.Length==0)return false;
        int previousEnd=0;
        foreach(object item in ranges){
            object[] range=item as object[];
            if(range==null||range.Length!=3||!(range[0] is int)||!(range[1] is int)||!(range[2] is int))return false;
            int start=(int)range[0],end=(int)range[1],style=(int)range[2];
            if(start<previousEnd||end<=start||end>text.Length)return false;
            if(!(style>=1&&style<=6||style>=11&&style<=16))return false;
            previousEnd=end;
        }
        return true;
    }
    static bool ValidMarks(Map row, Map marks){
        if(marks==null||marks.Count==0)return false;
        foreach(var field in marks){
            if(field.Key!="goal"&&field.Key!="run"&&field.Key!="detail")return false;
            if(!ValidRanges(Value(row,field.Key),field.Value))return false;
        }
        return true;
    }
    static bool ValidSizes(string group,Map values){
        if(values==null||values.Count==0)return false;
        foreach(var pair in values){
            string key=pair.Key;
            object value=pair.Value;
            if(group=="columnWidths"){
                DateTime date;
                if(key.Length!=10||!DateTime.TryParseExact(key,"yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out date)||date.Year<100||date.Year>9998)return false;
                if((value as string)=="full")continue;
            }else if(group=="rowScales"){
                if(key!="goal"&&key!="run"&&key!="detail")return false;
            }else if(key!="width"&&key!="height")return false;
            if(!(value is int||value is long||value is decimal||value is double))return false;
            double n=Convert.ToDouble(value,CultureInfo.InvariantCulture);
            if(!(n>0&&n<=(group=="rowScales"?1000:100000)))return false;
        }
        return true;
    }
    static bool Valid(string text){
        try {
            if(String.IsNullOrWhiteSpace(text))return false;
            Map doc=JSON().DeserializeObject(text) as Map;
            if(Value(doc,"format")!="dayfold-v2"||!doc.ContainsKey("days"))return false;
            foreach(string key in doc.Keys){
                if(key=="format"||key=="days")continue;
                if(key=="tipSize"||key=="columnWidths"||key=="rowScales"){
                    if(!ValidSizes(key,doc[key] as Map))return false;
                    continue;
                }
                if(key=="tipMarks"){
                    if(!ValidRanges(Value(doc,"tip"),doc[key]))return false;
                    continue;
                }
                if((key!="created"&&key!="tip")||Value(doc,key)==null)return false;
            }
            Map days=doc["days"] as Map;
            if(days==null)return false;
            DateTime when;
            foreach(var pair in days){
                Map r=pair.Value as Map;
                if(!DateTime.TryParseExact(pair.Key,"yyyy-MM-dd",CultureInfo.InvariantCulture, DateTimeStyles.None,out when)
                    || r==null || Value(r,"goal")==null || Value(r,"run")==null || Value(r,"detail")==null)return false;
                if(r.Count!=3&&(r.Count!=4||!r.ContainsKey("marks")||!ValidMarks(r,r["marks"] as Map)))return false;
            }
            return true;
        }catch(Exception){return false;}
    }
    // Only punctuation that Markdown can escape and JSON cannot. Escaped
    // quotes, slashes, backslashes, control codes and Unicode remain untouched.
    const string MarkdownPunctuation="!#$%&'()*+,-.:;<=>?@[]^_\x60{|}~";
    // Youdao's Markdown editor can escape array brackets outside JSON strings
    // and punctuation inside text columns or the global tip. Consume escapes in pairs.
    // Only accept a repair if the entire document passes schema validation.
    static string ReadText(string raw){
        if(String.IsNullOrWhiteSpace(raw)||raw.IndexOf('\\')<0)return raw;
        int copied=0;
        StringBuilder output=null;
        for(int i=0;i<raw.Length;i++){
            if(raw[i]=='\\'&&i+1<raw.Length&&(raw[i+1]=='['||raw[i+1]==']')){
                // Only marks can contain arrays in the accepted schema.
                if(output==null)output=new StringBuilder(raw.Length);
                output.Append(raw,copied,i-copied);
                copied=++i;
                continue;
            }
            if(raw[i]!='"')continue;
            int p=i-1;
            while(p>=0&&Char.IsWhiteSpace(raw[p]))p--;
            bool field=false;
            if(p>=0&&raw[p]==':'){
                p--;
                while(p>=0&&Char.IsWhiteSpace(raw[p]))p--;
                foreach(string name in new[]{"\"goal\"","\"run\"","\"detail\"","\"tip\""}){
                    if(p>=name.Length-1&&String.CompareOrdinal(raw,p-name.Length+1,name,0,name.Length)==0){
                        field=true;break;
                    }
                }
            }
            for(++i;i<raw.Length&&raw[i]!='"';i++){
                if(raw[i]!='\\')continue;
                if(++i>=raw.Length)return raw;
                if(!field||MarkdownPunctuation.IndexOf(raw[i])<0)continue;
                if(output==null)output=new StringBuilder(raw.Length);
                output.Append(raw,copied,i-1-copied);
                copied=i;
            }
        }
        if(output==null)return raw;
        string candidate=output.Append(raw,copied,raw.Length-copied).ToString();
        return Valid(candidate)?candidate:raw;
    }
    static string InvalidRead(string raw,bool afterWrite){
        if(afterWrite)return Fail("format","有道已收到写入请求，但回读的内容无法校验。已保留本机记录，请稍后重试。");
        if(String.IsNullOrWhiteSpace(raw))return Fail("format","有道返回了空正文，已暂停写入。请检查专用笔记是否被清空。");
        try{JSON().DeserializeObject(raw);}
        catch(Exception){return Fail("format","有道返回的正文无法解析为 JSON。已保留本机记录，未覆盖云端。");}
        return Fail("format","有道返回的 JSON 与 todolist_tool 记录格式不符。请检查专用笔记中的全局便签、尺寸、日期、三栏内容和高亮，云端未覆盖。");
    }
    static string Envelope(string raw,string text){
        // Send the unchanged source as the write precondition after recovery.
        return JSON().Serialize(new{ok=true,text=text,raw=raw==text?null:raw});
    }
    static bool SameSource(string a,string b){
        return a!=null&&b!=null&&a.TrimEnd('\r','\n')==b.TrimEnd('\r','\n');
    }
    public static string Handle(string body){
        SecureString used=null;
        try{
            var j=JSON();var req=j.DeserializeObject(body) as Map;
            string op=Value(req,"op");
            if(op=="ping"||op=="status"){
                bool connected=session!=null;
                bool prompt=!connected&&op=="status"&&Interlocked.Exchange(ref prompted,1)==0;
                return j.Serialize(new{ok=true,connected=connected,prompt=prompt});
            }
            if(op!="connect"&&op!="read"&&op!="write"&&op!="logout")return Fail("action","无效操作。");
            lock(Gate){
                if(op=="logout"){
                    ClearSession();
                    return j.Serialize(new{ok=true,connected=false});
                }
                if(op!="connect")used=session;
                string key=op=="connect"?(Value(req,"key")??"").Trim():SessionKey();
                req.Remove("key");
                if(String.IsNullOrWhiteSpace(key))return Fail("auth","请先在本机连接有道云笔记。");
                string expected=Value(req,"expected"),proposal=Value(req,"text");
                if(op=="write"&&(!Valid(ReadText(expected))||!Valid(proposal)))return Fail("format","同步数据不完整，已取消写入。");
                using(var api=new Youdao(key)){
                    string current=api.Read(Note);
                    string text=ReadText(current);
                    if(!Valid(text))return InvalidRead(current,false);
                    api.CheckWriteSchema(Note);
                    if(op=="connect")BeginSession(key);
                    if(op!="write")return Envelope(current,text);
                    if(!SameSource(current,expected))return Fail("changed","有道笔记刚刚有变动，正在重新合并。");
                    api.Write(Note,proposal);
                    string actual=api.Read(Note);
                    if(!SameSource(actual,proposal)){
                        Thread.Sleep(900);
                        actual=api.Read(Note);
                    }
                    string checkedText=ReadText(actual);
                    if(!Valid(checkedText))return InvalidRead(actual,true);
                    return Envelope(actual,checkedText);
                }
            }
        }catch(Youdao.Failure ex){
            // A failed replacement or a temporary network issue must not
            // discard another tab's successful connection.
            if(ex.Code=="auth"&&used!=null){
                lock(Gate){if(ReferenceEquals(used,session))ClearSession();}
            }
            return Fail(ex.Code,ex.Message);
        }
        catch(Exception){return Fail("other","同步未完成，已保留本机记录。请检查网络或重新连接。");}
    }
}
