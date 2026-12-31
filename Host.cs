using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("todolist_tool")]
[assembly: AssemblyProduct("todolist_tool")]

// Loopback only. One random launch URL and a separate, in-page API capability
// per process. The port is stable so the local browser profile keeps its data.
internal static class Host
{
    const int Port=38671, MaxBody=16*1024*1024, MaxHeader=24576;
    const string Resource="dayfold.html";
    static readonly string Authority="127.0.0.1:"+Port.ToString(CultureInfo.InvariantCulture);
    static readonly string Origin="http://"+Authority;
    static readonly string PagePath="/"+RandomToken()+"/", Token=RandomToken(), Nonce=RandomToken();
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static byte[] page;
    static int connected, busy, stopping;

    static string RandomToken()
    {
        byte[] bytes=new byte[32];
        using(RandomNumberGenerator gen=RandomNumberGenerator.Create())gen.GetBytes(bytes);
        return BitConverter.ToString(bytes).Replace("-","");
    }
    // Delete only the previous release's key for this note. Never load it.
    internal static void RemoveLegacyKey(string localAppData)
    {
        if(String.IsNullOrEmpty(localAppData))throw new DirectoryNotFoundException();
        string path=Path.Combine(localAppData,"DayfoldYoudao",Cloud.Note+".key");
        try{File.Delete(path);}
        catch(DirectoryNotFoundException){/* This account never used the old version. */}
    }
    static void OpenPage()
    {
        if(Volatile.Read(ref stopping)!=0)return;
        try{Process.Start(new ProcessStartInfo(Origin+PagePath){UseShellExecute=true});}
        catch(Exception)
        {
            MessageBox.Show("无法打开默认浏览器。请检查浏览器设置，然后双击托盘图标重试。","todolist_tool");
        }
    }
    static void RunTray(EventWaitHandle wake, TcpListener server)
    {
        Application.EnableVisualStyles();
        using(Stream image=Assembly.GetExecutingAssembly().GetManifestResourceStream("todolist_tool.ico"))
        using(Icon icon=new Icon(image,SystemInformation.SmallIconSize))
        using(var menu=new ContextMenuStrip())
        using(var tray=new NotifyIcon())
        using(var timer=new System.Windows.Forms.Timer{Interval=500})
        {
            var open=menu.Items.Add("打开时间记录",null,delegate {OpenPage();});
            menu.Items.Add(new ToolStripSeparator());
            var exit=menu.Items.Add("退出 todolist_tool");
            tray.Icon=icon;
            tray.Text="todolist_tool · 双击打开时间记录";
            tray.ContextMenuStrip=menu;
            tray.MouseDoubleClick+=delegate(object sender,MouseEventArgs e){
                if(e.Button==MouseButtons.Left)OpenPage();
            };
            exit.Click+=delegate {
                if(Interlocked.Exchange(ref stopping,1)!=0)return;
                open.Enabled=exit.Enabled=false;
                server.Stop();
                // Let an in-flight API call finish before disposing its session.
                if(Volatile.Read(ref busy)==0)Application.ExitThread();
                else tray.Text="todolist_tool · 正在完成当前请求，随后退出";
            };
            timer.Tick+=delegate {
                if(Volatile.Read(ref stopping)!=0){
                    if(Volatile.Read(ref busy)==0)Application.ExitThread();
                    return;
                }
                if(wake.WaitOne(0))OpenPage();
            };
            tray.Visible=true;
            timer.Start();
            try{
                OpenPage();
                Application.Run();
            }finally{
                timer.Stop();
                tray.Visible=false;
            }
        }
    }
    static void LoadPage()
    {
        using(Stream file=Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource))
        using(StreamReader input=new StreamReader(file,Utf8,true))
        {
            string html=input.ReadToEnd();
            if(!html.Contains("__DAYFOLD_TOKEN__"))throw new InvalidDataException();
            html=html.Replace("__DAYFOLD_TOKEN__",Token);
            html=Regex.Replace(html,@"<script(?=[\s>])","<script nonce=\""+Nonce+"\"",RegexOptions.IgnoreCase);
            page=Utf8.GetBytes(html);
        }
    }
    [STAThread]
    public static void Main()
    {
        try
        {
            // Keep these wake-only events local to this desktop session and
            // user. The token's default ACL also works for restricted tokens.
            string sid;
            using(WindowsIdentity identity=WindowsIdentity.GetCurrent())sid=identity.User.Value;
            bool first,firstModern;
            using(EventWaitHandle wake=new EventWaitHandle(false,EventResetMode.AutoReset,
                @"Local\Dayfold.Youdao.38671."+sid,out first))
            using(EventWaitHandle modern=new EventWaitHandle(false,EventResetMode.ManualReset,
                @"Local\Dayfold.Youdao.38671.v17."+sid,out firstModern))
            {
                // Older releases listen on the same port. Never silently open
                // their obsolete page when the user starts the fixed binary.
                if(!first){
                    if(!firstModern){wake.Set();return;}
                    modern.Dispose();
                    wake.Dispose();
                    MessageBox.Show("旧版程序仍在运行。请先确认旧版已同步，关闭旧版页面，右键单击系统托盘图标并选择「退出 todolist_tool」，再启动新版。旧版没有托盘图标时，可在任务管理器中结束旧版进程。","todolist_tool · 版本更新");
                    return;
                }
                LoadPage();
                ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
                TcpListener server=new TcpListener(IPAddress.Loopback,Port);
                server.ExclusiveAddressUse=true;
                server.Start(32);
                try
                {
                    try{RemoveLegacyKey(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));}
                    catch(Exception){
                        MessageBox.Show("未能删除旧版密钥文件。请检查文件权限后重启程序重试。\n%LOCALAPPDATA%\\DayfoldYoudao\\"+Cloud.Note+".key\n新版不会读取该文件或保存新密钥到磁盘。","todolist_tool · 清理旧密钥",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                    ThreadPool.QueueUserWorkItem(delegate {AcceptLoop(server);});
                    RunTray(wake,server);
                }
                finally{
                    Interlocked.Exchange(ref stopping,1);
                    server.Stop();
                    Cloud.ClearSession();
                }
            }
        }
        catch(SocketException)
        {
            MessageBox.Show("无法使用本机端口 38671，请关闭占用端口的程序后重试。","todolist_tool");
        }
        catch(Exception)
        {
            MessageBox.Show("无法启动 todolist_tool，请检查默认浏览器和应用文件是否可用。","todolist_tool");
        }
    }
    static void AcceptLoop(TcpListener server)
    {
        for(;;)
        {
            TcpClient client;
            try{client=server.AcceptTcpClient();}
            catch(SocketException){return;}
            catch(ObjectDisposedException){return;}
            catch(InvalidOperationException){return;}
            if(Interlocked.Increment(ref connected)>12)
            {
                Interlocked.Decrement(ref connected);client.Close();continue;
            }
            ThreadPool.QueueUserWorkItem(Serve,client);
        }
    }
    static void Serve(object state)
    {
        try
        {
            using(TcpClient c=(TcpClient)state)
            {
                IPEndPoint remote=c.Client.RemoteEndPoint as IPEndPoint;
                if(remote==null||!IPAddress.IsLoopback(remote.Address))return;
                c.ReceiveTimeout=10000;c.SendTimeout=15000;
                using(BufferedStream s=new BufferedStream(c.GetStream(),8192))
                {
                    try{Route(s);}
                    catch(InvalidDataException){Fail(s,"400 Bad Request");}
                    catch(DecoderFallbackException){Fail(s,"400 Bad Request");}
                }
            }
        }
        catch(Exception){/* Closed tab, interrupted or malformed local request. */}
        finally{Interlocked.Decrement(ref connected);}
    }
    static string ReadHeaders(Stream s)
    {
        byte[] bytes=new byte[MaxHeader];
        for(int i=0;i<bytes.Length;i++)
        {
            int x=s.ReadByte();
            if(x<0||x>126||(x<32&&x!=13&&x!=10&&x!=9))throw new InvalidDataException();
            bytes[i]=(byte)x;
            if(i>=3&&x==10&&bytes[i-1]==13&&bytes[i-2]==10&&bytes[i-3]==13)
                return Encoding.ASCII.GetString(bytes,0,i-3);
        }
        throw new InvalidDataException();
    }
    static void Route(Stream s)
    {
        string[] lines=ReadHeaders(s).Split(new[]{"\r\n"},StringSplitOptions.None);
        var h=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        for(int i=1;i<lines.Length;i++)
        {
            int colon=lines[i].IndexOf(':');
            if(colon<=0)throw new InvalidDataException();
            string k=lines[i].Substring(0,colon);
            if(!Regex.IsMatch(k,@"\A[A-Za-z0-9_-]+\z")||h.ContainsKey(k))throw new InvalidDataException();
            h.Add(k,lines[i].Substring(colon+1).Trim());
        }
        string host,origin,site;
        if(!h.TryGetValue("Host",out host)||host!=Authority||
            (h.TryGetValue("Origin",out origin)&&origin!=Origin)||
            (h.TryGetValue("Sec-Fetch-Site",out site)&&site!="same-origin"&&site!="none"))
        {Fail(s,"403 Forbidden");return;}
        if(h.ContainsKey("Transfer-Encoding")||h.ContainsKey("Content-Encoding")||h.ContainsKey("Expect"))
        {Fail(s,"400 Bad Request");return;}
        if(lines[0]=="GET "+PagePath+" HTTP/1.1")
        {
            Send(s,"200 OK","text/html",page);return;
        }
        if(lines[0]!="POST /api HTTP/1.1"){Fail(s,"404 Not Found");return;}
        string secret,type,len;
        if(origin!=Origin||!h.TryGetValue("X-Dayfold",out secret)||secret!=Token)
        {Fail(s,"403 Forbidden");return;}
        if(!h.TryGetValue("Content-Type",out type)||
           !Regex.IsMatch(type,@"\Aapplication/json(?:\s*;\s*charset\s*=\s*""?utf-8""?)?\z",RegexOptions.IgnoreCase))
        {Fail(s,"415 Unsupported Media Type");return;}
        int n;
        if(!h.TryGetValue("Content-Length",out len)||!Int32.TryParse(len,NumberStyles.None,CultureInfo.InvariantCulture,out n)||n<=0)
        {Fail(s,"400 Bad Request");return;}
        if(n>MaxBody){Fail(s,"413 Payload Too Large");return;}
        byte[] bytes=new byte[n];
        string body;
        try{
            int used=0;
            while(used<n)
            {
                int got=s.Read(bytes,used,n-used);
                if(got==0)throw new InvalidDataException();
                used+=got;
            }
            body=Utf8.GetString(bytes);
        }finally{Array.Clear(bytes,0,bytes.Length);}
        Interlocked.Increment(ref busy);
        try
        {
            if(Volatile.Read(ref stopping)!=0){Fail(s,"503 Service Unavailable");return;}
            byte[] result;
            try{result=Utf8.GetBytes(Cloud.Handle(body));}
            catch(Exception){Fail(s,"500 Internal Server Error");return;}
            Send(s,"200 OK","application/json",result);
        }
        finally{Interlocked.Decrement(ref busy);}
    }
    static void Fail(Stream s,string status)
    {
        string msg=status.StartsWith("413",StringComparison.Ordinal)?"请求超过 16 MB，请减少内容后重试。":"本机请求未完成，请重新打开 todolist_tool。";
        Send(s,status,"application/json",Utf8.GetBytes("{\"ok\":false,\"error\":\""+msg+"\"}"));
    }
    static void Send(Stream s,string status,string mime,byte[] data)
    {
        string header="HTTP/1.1 "+status+"\r\nContent-Type: "+mime+"; charset=utf-8\r\n"+
            "Content-Length: "+data.Length.ToString(CultureInfo.InvariantCulture)+"\r\nConnection: close\r\n"+
            "Cache-Control: no-store, private\r\nPragma: no-cache\r\nX-Content-Type-Options: nosniff\r\n"+
            "X-Frame-Options: DENY\r\nReferrer-Policy: same-origin\r\nCross-Origin-Resource-Policy: same-origin\r\n"+
            "Cross-Origin-Opener-Policy: same-origin\r\n"+
            "Content-Security-Policy: default-src 'none'; script-src 'nonce-"+Nonce+"'; style-src 'unsafe-inline'; "+
            "connect-src 'self'; img-src 'self' data: blob:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'\r\n\r\n";
        byte[] head=Encoding.ASCII.GetBytes(header);
        s.Write(head,0,head.Length);s.Write(data,0,data.Length);s.Flush();
    }
}
