using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal static class Delivery {
    public static string Profile { get { return Path.GetFullPath(Environment.GetEnvironmentVariable("CODEX_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")).TrimEnd(Path.DirectorySeparatorChar); } }

    static string Executable() {
        string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        if (File.Exists(desktop)) return desktop;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
            if (!Path.IsPathRooted(dir)) continue;
            string path = Path.Combine(dir, "codex.exe");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("codex.exe");
    }

    sealed class Client : IDisposable {
        readonly Process child;
        int sequence;
        internal Client(string executable,string folder) {
            var start=new ProcessStartInfo(executable,"app-server --stdio") { UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=folder,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8 };
            child=Process.Start(start);
            try {
                child.BeginErrorReadLine();
                Call("initialize",Wire.Obj("clientInfo",Wire.Obj("name","codex_passport","version","2"),"capabilities",Wire.Obj("experimentalApi",true)));
                Write(Wire.Obj("method","initialized"));
            } catch { Dispose(); throw; }
        }
        void Write(D message) {
            byte[] data=Encoding.UTF8.GetBytes(Wire.Json(message)+"\n");
            var stream=child.StandardInput.BaseStream; stream.Write(data,0,data.Length);stream.Flush();
        }
        internal D Call(string method,D args) {
            int id=++sequence;
            Write(Wire.Obj("id",id,"method",method,"params",args));
            var timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<8000) {
                var line=child.StandardOutput.ReadLineAsync();
                if (!line.Wait((int)Math.Max(1,8000-timer.ElapsedMilliseconds)) || line.Result==null) break;
                var message=Wire.Parse(line.Result);
                if (!Equals(Wire.Get(message,"id"),id)) continue;
                var result=Wire.Get(message,"result") as D;
                if (result==null) throw new InvalidDataException(method+" rejected");
                return result;
            }
            throw new TimeoutException(method);
        }
        public void Dispose() {
            try {child.StandardInput.Close(); if (!child.WaitForExit(1200)) child.Kill();}
            finally {child.Dispose();}
        }
    }

    internal static bool SameText(object input,string text) {
        var parts=input as IList;
        if (parts==null || parts.Count!=1) return false;
        var part=parts[0] as D;
        return Wire.S(part,"type")=="text" && Wire.S(part,"text")==text;
    }
    internal static bool Match(D item,string idKey,string textKey,string id,string text) {
        if (Wire.S(item,idKey)!=id) return false;
        if (!SameText(Wire.Get(item,textKey),text)) throw new InvalidDataException("Message ID content mismatch");
        return true;
    }

    // The owner drains this persistent queue. The short-lived client never resumes the thread.
    internal static string Route(D reply, Func<string,D,D> call,bool inspectOnly) {
        Guid target,card;
        string folder=Wire.S(reply,"folder"), text=Wire.S(reply,"text");
        if (!Guid.TryParseExact(Wire.S(reply,"thread"),"D",out target) || !Guid.TryParseExact(Wire.S(reply,"id"),"N",out card) ||
            !Directory.Exists(folder) || String.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Incomplete delivery route");
        string thread=target.ToString("D"), id=card.ToString("D");
        D meta=Wire.Get(call("thread/read",Wire.Obj("threadId",thread,"includeTurns",false)),"thread") as D;
        if (Wire.S(meta,"id")!=thread || !String.Equals(Path.GetFullPath(folder).TrimEnd('\\','/'),
            Path.GetFullPath(Wire.S(meta,"cwd")).TrimEnd('\\','/'),StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Thread route changed");
        bool queued=false; string cursor=null;
        do {
            var page=call("thread/queue/list",Wire.Obj("threadId",thread,"cursor",cursor,"limit",100));
            foreach(D entry in (IList)page["data"]) if(Match(entry,"clientUserMessageId","input",id,text)) queued=true;
            cursor=Wire.S(page,"nextCursor");
        } while(cursor.Length>0 && !queued);
        // A prior worker may have crashed after adding the item but before recording the receipt.
        if (!queued) {
            cursor=null;
            do {
                var page=call("thread/turns/list",Wire.Obj("threadId",thread,"limit",35,"itemsView","summary","cursor",cursor));
                foreach(D turn in (IList)page["data"]) foreach(D item in (IList)turn["items"]) {
                    if (Wire.S(item,"type")=="userMessage" && Match(item,"clientId","content",id,text)) return "received";
                }
                cursor=Wire.S(page,"nextCursor");
            } while(cursor.Length>0);
        }
        if (queued) return "queued";
        if (inspectOnly) return "missing";
        var input=new[]{Wire.Obj("type","text","text",text)};
        var result=call("thread/queue/add",Wire.Obj("threadId",thread,"clientUserMessageId",id,"input",input));
        var receipt=Wire.Get(result,"queuedSubmission") as D;
        if (!Match(receipt,"clientUserMessageId","input",id,text) || Wire.S(receipt,"id").Length==0) throw new InvalidDataException("Invalid queue receipt");
        return "queued";
    }

    internal static string Send(D item,bool inspectOnly) {
        using(var client=new Client(Executable(),Wire.S(item,"folder"))) return Route(item,client.Call,inspectOnly);
    }
    public static void Run(CancellationToken stop) {
        while (!stop.IsCancellationRequested) {
            try {
                var item=Wire.Call(Wire.Obj("op","take_reply_v2","profile",Profile),stop);
                string id=Wire.S(item,"id");
                if (id.Length>0) {
                    bool inspect=Equals(Wire.Get(item,"inspect"),true);
                    string status=inspect ? "pending" : "review";
                    try { status=Send(item,inspect); }
                    finally { Wire.Call(Wire.Obj("op","finish_reply_v2","id",id,"state",status,"inspect",inspect),stop); }
                }
            } catch(Exception) { if(stop.IsCancellationRequested) return; }
            stop.WaitHandle.WaitOne(1500);
        }
    }
}
}
