using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

// One instance represents a single, sequential sync transaction.
// No cookies, redirects, disk cache or automatic retries on writes.
public sealed class Youdao : IDisposable
{
    public sealed class Failure : Exception
    {
        public readonly string Code;
        public Failure(string code, string msg) : base(msg) { Code=code; }
    }

    static readonly Uri Entry=new Uri("https://open.mail.163.com/api/ynote/mcp/sse");
    const string ReadTool="getNoteTextContent", WriteTool="updateMarkdownNote";
    const int Limit=32*1024*1024, Timeout=20000;
    readonly JavaScriptSerializer json=new JavaScriptSerializer { MaxJsonLength=Limit, RecursionLimit=64 };
    readonly string group="todolist_tool-"+Guid.NewGuid().ToString("N");
    readonly Dictionary<string,Map> schemas=new Dictionary<string,Map>();
    string key;
    Uri endpoint;
    HttpWebRequest stream;
    HttpWebResponse response;
    StreamReader reader;
    int next;

    public Youdao(string apiKey)
    {
        key=(apiKey??"").Trim();
        if(!Regex.IsMatch(key,@"\A[!-~]{1,4096}\z")) throw Auth();
    }
    static Failure Auth() { return new Failure("auth","有道授权失败，请检查 API Key 和笔记访问权限。"); }
    static Failure Protocol() { return new Failure("protocol","有道服务返回格式异常，本次同步未确认。"); }
    static Failure Shape() { return new Failure("schema","有道未提供兼容的笔记接口，请检查授权和 Markdown 笔记类型。"); }
    static Failure BadContent() { return new Failure("content","未能取得完整笔记正文，请在有道中检查笔记内容和权限。"); }
    static Failure NoteType() { return new Failure("format","有道只支持更新 Markdown 笔记，请使用专用的 .md 笔记。"); }
    static Failure Remote(bool write)
    {
        return new Failure("remote",write?"有道未确认写入，请检查目标是否为可编辑的 Markdown 笔记。":"有道读取失败，请检查笔记链接、账号和访问权限。");
    }
    static object Get(Map obj,string name) { object x; return obj!=null && obj.TryGetValue(name,out x)?x:null; }
    static string S(Map obj,string name) { return Convert.ToString(Get(obj,name))??""; }
    static bool Flag(Map obj,string name) { return String.Equals(S(obj,name),"true",StringComparison.OrdinalIgnoreCase); }
    static bool IsBad(Map obj)
    {
        if(obj==null) return false;
        string code=S(obj,"code"),err=S(obj,"error");
        return Flag(obj,"isError")||Flag(obj,"failed")||String.Equals(S(obj,"success"),"false",StringComparison.OrdinalIgnoreCase)
            ||(code!=""&&code!="0"&&code!="200"&&code!="SUCCESS")
            ||(err!=""&&err!="0"&&err!="False");
    }
    static Failure ServerError(string text,bool write)
    {
        if(Regex.IsMatch(text,@"10002|unauthori[sz]ed|authentication failed|invalid api.?key|鉴权失败|密钥无效",RegexOptions.IgnoreCase))return Auth();
        if(Regex.IsMatch(text,@"429|rate.limit|too many requests|过于频繁|限流",RegexOptions.IgnoreCase))
            return new Failure("ratelimit","有道请求过于频繁，请稍后重试。");
        if(write&&Regex.IsMatch(text,@"markdown|\.md\b|笔记类型",RegexOptions.IgnoreCase))return NoteType();
        return Remote(write);
    }

    public string Read(string fileId) { return Invoke(fileId,null); }
    public void CheckWriteSchema(string fileId)
    {
        Map schema;
        if(!schemas.TryGetValue(WriteTool,out schema))throw Shape();
        Arguments(schema,fileId,"{}");
    }
    public void Write(string fileId,string jsonText)
    {
        if(String.IsNullOrWhiteSpace(jsonText))throw BadContent();
        Invoke(fileId,jsonText);
    }
    string Invoke(string fileId,string body)
    {
        bool write=body!=null;
        if(!Regex.IsMatch(fileId??"",@"\A[a-zA-Z0-9_-]{1,256}\z"))throw new Failure("format","有道笔记标识无效。");
        try
        {
            if(key==null)throw Protocol();
            if(reader==null)Connect();
            string name=write?WriteTool:ReadTool;
            Map schema;
            if(!schemas.TryGetValue(name,out schema))throw Shape();
            Map args=Arguments(schema,fileId,body);
            Map result=Call("tools/call",new { name=name,arguments=args },write);
            if(IsBad(result))throw ServerError(json.Serialize(result),write);
            if(write)
            {
                // A successful tool call alone is not proof of persistence. The caller re-reads.
                Map data=Get(result,"structuredContent") as Map;
                if(IsBad(data))throw ServerError(json.Serialize(data),true);
                object[] parts=Get(result,"content") as object[];
                if(parts!=null)foreach(object part in parts)
                {
                    string text=S(part as Map,"text");
                    if(IsBad(ParseMap(text))||Regex.IsMatch(text,@"^\s*(?:error\b|failed\b|失败|错误|更新失败|不支持)",RegexOptions.IgnoreCase))
                        throw ServerError(text,true);
                }
                return null;
            }
            return ReadResult(result,fileId);
        }
        catch(Failure){throw;}
        catch(WebException e)
        {
            using(HttpWebResponse r=e.Response as HttpWebResponse)
            {
                int status=r==null?0:(int)r.StatusCode;
                if(status==401||status==403)throw Auth();
                if(status==429)throw ServerError("429",write);
                if(status>=400&&status<500)throw Remote(write);
            }
            throw new Failure("network","无法连接有道服务或响应超时，请检查网络后再同步。");
        }
        catch(IOException){throw new Failure("network","有道连接中断，请稍后重试。");}
        catch(Exception){throw Protocol();}
    }

    static Map Arguments(Map schema,string id,string text)
    {
        Map props=Get(schema,"properties") as Map;
        if(props==null)throw Shape();
        Map args=new Map();
        bool hadId=false,hadBody=false;
        foreach(string k in new[]{"fileId","noteId","file_id","note_id","id"})
            if(props.ContainsKey(k)){args[k]=id;hadId=true;break;}
        if(text!=null)
            foreach(string k in new[]{"content","markdownContent","noteContent","markdown","text","body","markdownText","newContent"})
                if(props.ContainsKey(k)){args[k]=text;hadBody=true;break;}
        if(!hadId||(text!=null&&!hadBody))throw Shape();
        object[] required=Get(schema,"required") as object[];
        if(required!=null)foreach(object k in required)if(!args.ContainsKey(Convert.ToString(k)))throw Shape();
        return args;
    }

    Map ParseMap(string s)
    {
        if(s==null||!s.TrimStart().StartsWith("{",StringComparison.Ordinal))return null;
        try{return json.DeserializeObject(s) as Map;}
        catch(ArgumentException){return null;}
        catch(InvalidOperationException){return null;}
    }
    string ReadResult(Map result,string file)
    {
        Map structured=Get(result,"structuredContent") as Map;
        if(IsBad(structured))throw ServerError(json.Serialize(structured),false);
        object[] content=Get(result,"content") as object[];
        if(content!=null&&content.Length==1)
        {
            Map p=content[0] as Map;
            string text=Get(p,"text") as string;
            if(S(p,"type")!="text"||text==null)throw BadContent();
            if(!String.IsNullOrWhiteSpace(text)||structured==null)return Unwrap(text,file,0);
        }
        if(content!=null&&content.Length>1)throw BadContent();
        if(structured!=null)return Unwrap(structured,file,0);
        throw BadContent();
    }
    string Unwrap(object value,string file,int depth)
    {
        if(depth>6)throw BadContent();
        string raw=value as string;
        Map m=value as Map??ParseMap(raw);
        if(m==null)
        {
            if(raw==null)throw BadContent();
            if(Regex.IsMatch(raw,@"^\s*(?:error\b|failed\b|错误|读取失败|鉴权失败|无权访问)",RegexOptions.IgnoreCase))
                throw ServerError(raw,false);
            return raw;
        }
        if(m.ContainsKey("format")||m.ContainsKey("days"))return raw??json.Serialize(m);
        if(IsBad(m))throw ServerError(json.Serialize(m),false);
        if(Flag(m,"truncated")||Flag(m,"isTruncated")||Flag(m,"hasMore"))throw BadContent();
        if(S(m,"fileId")!=""&&S(m,"fileId")!=file)throw BadContent();
        if(S(m,"fileName").EndsWith(".note",StringComparison.OrdinalIgnoreCase)
            ||Regex.IsMatch(S(m,"fileType"),@"^\.?note$",RegexOptions.IgnoreCase))throw NoteType();
        foreach(string k in new[]{"data","result","textContent","noteContent","content","text","body"})
        {
            object item=Get(m,k);
            if(!(item is string)&&!(item is Map))continue;
            string data=Unwrap(item,file,depth+1);
            if(String.IsNullOrWhiteSpace(data))
            {
                // Never treat an unknown metadata envelope or a null field as an empty note.
                foreach(string extra in m.Keys)
                    if(extra!=k&&!Regex.IsMatch(extra,@"^(?:code|success|fileId|noteId|fileName|title|fileType|type|size|version|updateTime|modifyTime|createTime|parentId|truncated|isTruncated|hasMore)$"))
                        throw BadContent();
                if((k=="data"||k=="result")&&!m.ContainsKey("code")&&!Flag(m,"success"))throw BadContent();
            }
            return data;
        }
        if(raw==null)throw BadContent();
        return raw;
    }

    HttpWebRequest Request(Uri uri,string method)
    {
        if(uri==null||uri.Scheme!=Uri.UriSchemeHttps||uri.Host!=Entry.Host||!uri.IsDefaultPort||uri.UserInfo!=""||uri.Fragment!="")
            throw Protocol();
        HttpWebRequest req=(HttpWebRequest)WebRequest.Create(uri);
        req.Method=method;req.AllowAutoRedirect=false;req.ConnectionGroupName=group;
        req.Timeout=Timeout;req.ReadWriteTimeout=Timeout;
        req.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        req.Headers["x-api-key"]=key;
        req.Accept=method=="GET"?"text/event-stream":"application/json, text/event-stream";
        req.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        req.ServicePoint.ConnectionLimit=Math.Max(3,req.ServicePoint.ConnectionLimit);
        return req;
    }
    void Connect()
    {
        stream=Request(Entry,"GET");
        response=(HttpWebResponse)stream.GetResponse();
        if(response.StatusCode!=HttpStatusCode.OK||!response.ContentType.StartsWith("text/event-stream",StringComparison.OrdinalIgnoreCase))
            throw Protocol();
        reader=new StreamReader(response.GetResponseStream(),new UTF8Encoding(false,true),true,4096);
        string route=Event("endpoint",Stopwatch.StartNew());
        if(!Uri.TryCreate(Entry,route.Trim(),out endpoint))throw Protocol();
        Map hello=Call("initialize",new { protocolVersion="2024-11-05",capabilities=new Map(),
              clientInfo=new {name="todolist_tool",version="1.0"} },false);
        if(!hello.ContainsKey("protocolVersion"))throw Protocol();
        Post(new { jsonrpc="2.0",method="notifications/initialized",@params=new Map() });
        Map request=new Map();
        for(int i=0;i<12;i++)
        {
            Map available=Call("tools/list",request,false);
            object[] items=Get(available,"tools") as object[];
            if(items==null)throw Shape();
            foreach(object item in items)
            {
                Map tool=item as Map;
                string n=S(tool,"name");
                if(n==ReadTool||n==WriteTool)schemas[n]=Get(tool,"inputSchema") as Map;
            }
            string cursor=S(available,"nextCursor");
            if(cursor==""||schemas.Count==2)break;
            request["cursor"]=cursor;
        }
    }
    void Post(object message)
    {
        byte[] data=Encoding.UTF8.GetBytes(json.Serialize(message));
        HttpWebRequest req=Request(endpoint,"POST");
        req.ContentType="application/json; charset=utf-8";req.ContentLength=data.Length;
        using(Stream s=req.GetRequestStream())s.Write(data,0,data.Length);
        using(HttpWebResponse r=(HttpWebResponse)req.GetResponse())
            if((int)r.StatusCode<200||(int)r.StatusCode>=300)throw Protocol();
    }
    Map Call(string method,object input,bool write)
    {
        int id=++next;
        Post(new {jsonrpc="2.0",id=id,method=method,@params=input});
        Stopwatch sw=Stopwatch.StartNew();
        for(int i=0;i<50;i++)
        {
            string text=Event("message",sw);
            Map m=ParseMap(text);
            if(m==null)throw Protocol();
            if(S(m,"method")=="ping"&&m.ContainsKey("id"))
            {Post(new {jsonrpc="2.0",id=m["id"],result=new Map()});continue;}
            if(S(m,"id")!=id.ToString())continue;
            if(Get(m,"error")!=null)throw ServerError(text,write);
            Map result=Get(m,"result") as Map;
            if(result==null)throw Protocol();
            return result;
        }
        throw Protocol();
    }
    string Event(string want,Stopwatch sw)
    {
        string type="message";
        StringBuilder data=new StringBuilder();
        while(sw.ElapsedMilliseconds<Timeout)
        {
            string line=reader.ReadLine();
            if(line==null)throw new IOException();
            if(line.Length==0)
            {
                if(data.Length>0&&type==want)return data.ToString(0,data.Length-1);
                data.Clear();type="message";continue;
            }
            if(line.StartsWith("event:",StringComparison.Ordinal))type=line.Substring(6).Trim();
            if(line.StartsWith("data:",StringComparison.Ordinal))
            {
                if(data.Length+line.Length>Limit)throw BadContent();
                data.Append(line.Substring(line.StartsWith("data: ",StringComparison.Ordinal)?6:5)).Append('\n');
            }
        }
        throw new Failure("network","有道响应超时，请稍后重新同步。");
    }
    public void Dispose()
    {
        key=null;
        if(stream!=null)stream.Abort();
        if(reader!=null)reader.Dispose();
        if(response!=null)response.Close();
        if(stream!=null)stream.ServicePoint.CloseConnectionGroup(group);
    }
}
