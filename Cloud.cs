using System;
using System.Net;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

static class Cloud
{
    // Never accept a destination from the browser or from an imported JSON file.
    const string Note="WEBe1a18cfde6071e9ce2f0bfa06c6aa4b4";
    static readonly string Dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DayfoldYoudao");
    static readonly string Vault=Path.Combine(Dir,Note+".key");
    static readonly byte[] Purpose=Encoding.UTF8.GetBytes("Dayfold/"+Note);
    static readonly object Gate=new object();
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    static Cloud(){ ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
    static JavaScriptSerializer JSON(){return new JavaScriptSerializer{MaxJsonLength=32*1024*1024,RecursionLimit=32};}
    static string Value(Map m, string k){
        object v;return m!=null && m.TryGetValue(k,out v)?v as string:null;
    }
    static string Fail(string code,string message){
        return JSON().Serialize(new{ok=false,code=code,message=message});
    }
    static string ReadKey(){
        if(!File.Exists(Vault))return null;
        byte[] plain=ProtectedData.Unprotect(File.ReadAllBytes(Vault),Purpose,DataProtectionScope.CurrentUser);
        try{return Utf8.GetString(plain);}finally{Array.Clear(plain,0,plain.Length);}
    }
    static void StoreKey(string key){
        Directory.CreateDirectory(Dir);
        byte[] plain=Utf8.GetBytes(key);
        string path=Path.Combine(Dir,Guid.NewGuid().ToString("N")+".tmp");
        try {
            File.WriteAllBytes(path,ProtectedData.Protect(plain,Purpose,DataProtectionScope.CurrentUser));
            if(File.Exists(Vault))File.Replace(path,Vault,null);else File.Move(path,Vault);
        }finally{Array.Clear(plain,0,plain.Length);if(File.Exists(path))File.Delete(path);}
    }
    // Textarea offsets and string.Length both count UTF-16 code units.
    static bool ValidMarks(Map row, Map marks){
        if(marks==null||marks.Count==0)return false;
        foreach(var field in marks){
            if(field.Key!="goal"&&field.Key!="run"&&field.Key!="detail")return false;
            // New notes store each list as a JSON string so its square brackets
            // can be written as Unicode escapes. Old notes used actual arrays.
            string encoded=field.Value as string;
            object[] ranges=(encoded==null?field.Value:JSON().DeserializeObject(encoded)) as object[];
            if(ranges==null||ranges.Length==0)return false;
            int length=Value(row,field.Key).Length,previousEnd=0;
            foreach(object item in ranges){
                object[] range=item as object[];
                if(range==null||range.Length!=3||!(range[0] is int)||!(range[1] is int)||!(range[2] is int))return false;
                int start=(int)range[0],end=(int)range[1],style=(int)range[2];
                if(start<previousEnd||end<=start||end>length)return false;
                if(!(style>=1&&style<=6||style>=11&&style<=16))return false;
                previousEnd=end;
            }
        }
        return true;
    }
    static bool Valid(string text){
        try {
            if(String.IsNullOrWhiteSpace(text))return false;
            Map doc=JSON().DeserializeObject(text) as Map;
            if(Value(doc,"format")!="dayfold-v2"||!doc.ContainsKey("days"))return false;
            if(doc.Count!=2&&(doc.Count!=3||Value(doc,"created")==null))return false;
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
    // Youdao's Markdown editor can escape array brackets outside JSON strings
    // and stars inside text columns. Consume existing JSON escapes in pairs.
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
                foreach(string name in new[]{"\"goal\"","\"run\"","\"detail\""}){
                    if(p>=name.Length-1&&String.CompareOrdinal(raw,p-name.Length+1,name,0,name.Length)==0){
                        field=true;break;
                    }
                }
            }
            for(++i;i<raw.Length&&raw[i]!='"';i++){
                if(raw[i]!='\\')continue;
                if(++i>=raw.Length)return raw;
                if(!field||raw[i]!='*')continue;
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
        return Fail("format","有道返回的 JSON 与 todolist_tool 记录格式不符。请检查专用笔记中的日期、三栏内容和高亮，云端未覆盖。");
    }
    static string Envelope(string raw,string text){
        // Send the unchanged source as the write precondition after recovery.
        return JSON().Serialize(new{ok=true,text=text,raw=raw==text?null:raw});
    }
    static bool SameSource(string a,string b){
        return a!=null&&b!=null&&a.TrimEnd('\r','\n')==b.TrimEnd('\r','\n');
    }
    public static string Handle(string body){
        try{
            var j=JSON();var req=j.DeserializeObject(body) as Map;
            string op=Value(req,"op");
            if(op=="ping"||op=="status")return j.Serialize(new{ok=true,connected=File.Exists(Vault)});
            if(op!="connect"&&op!="read"&&op!="write"&&op!="logout")return Fail("action","无效操作。");
            lock(Gate){
                if(op=="logout"){
                    if(File.Exists(Vault))File.Delete(Vault);
                    return j.Serialize(new{ok=true,connected=false});
                }
                string key=op=="connect"?(Value(req,"key")??"").Trim():ReadKey();
                if(String.IsNullOrWhiteSpace(key))return Fail("auth","请先在本机连接有道云笔记。");
                string expected=Value(req,"expected"),proposal=Value(req,"text");
                if(op=="write"&&(!Valid(ReadText(expected))||!Valid(proposal)))return Fail("format","同步数据不完整，已取消写入。");
                using(var api=new Youdao(key)){
                    string current=api.Read(Note);
                    string text=ReadText(current);
                    if(!Valid(text))return InvalidRead(current,false);
                    api.CheckWriteSchema(Note);
                    if(op=="connect")StoreKey(key);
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
        }catch(Youdao.Failure ex){return Fail(ex.Code,ex.Message);}
        catch(CryptographicException){return Fail("auth","当前 Windows 用户无法解锁本机授权，请重新连接。");}
        catch(IOException){return Fail("disk","无法访问本机授权文件，请检查用户目录。");}
        catch(UnauthorizedAccessException){return Fail("disk","没有权限读写本机授权，请检查用户目录。");}
        catch(Exception){return Fail("other","同步未完成，已保留本机记录。请检查网络或重新连接。");}
    }
}
