using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal static class Mcp {
    static readonly object output=new object();
    static readonly ConcurrentDictionary<string,CancellationTokenSource> pending=new ConcurrentDictionary<string,CancellationTokenSource>();
    static D O(params object[] a) { return Wire.Obj(a); }
    static void Send(object id,string key,object value) {
        lock(output) {Console.WriteLine(Wire.Json(O("jsonrpc","2.0","id",id,key,value)));Console.Out.Flush();}
    }
    static D Schema(D properties,params string[] required) {return O("type","object","properties",properties,"required",required,"additionalProperties",false);}
    static object[] Tools() {
        var str=O("type","string","minLength",1);
        return new[]{
            O("name","passport_hook","description","Codex runtime lifecycle handler. Models should use passport_ask or passport_notify.","inputSchema",Schema(O("event",O("type","object")),"event")),
            O("name","passport_ask","description","Ask the person wearing the paired Passport to choose 1 of 2–5 options. Waits up to 50 seconds. Use the returned choice in this conversation. If unavailable, ask in chat.","inputSchema",Schema(O("text",str,"source",str,"options",O("type","array","items",str,"minItems",2,"maxItems",5)),"text","source","options")),
            O("name","passport_notify","description","Send a concise result, error or reminder to the LAN device. Source is a short project or task label.","inputSchema",Schema(O("text",str,"source",str,"kind",O("type","string","enum",new[]{"done","failed","note"})),"text","source","kind"))};
    }
    static void Invoke(object id,D p,CancellationTokenSource cancel) {
        try {
            string name=Wire.S(p,"name"); var args=Wire.Get(p,"arguments") as D;
            if(name=="passport_hook" && Wire.Get(args,"event") is D) {
                var decision=Program.Hook((D)args["event"],cancel.Token);
                if(!cancel.IsCancellationRequested) Send(id,"result",O("structuredContent",decision,"content",new[]{O("type","text","text",Wire.Json(decision))}));
                return;
            }
            if(args==null || (name!="passport_ask" && name!="passport_notify")) { Send(id,"error",O("code",-32602,"message","Unknown tool or missing arguments"));return; }
            var msg=O("source",Wire.S(args,"source"),"text",Wire.S(args,"text"),"kind",Wire.S(args,"kind"));
            if(name=="passport_ask") { msg["kind"]="ask"; msg["options"]=Wire.Get(args,"options");msg["wait"]=50; }
            else if(!new[]{"done","failed","note"}.Contains(Wire.S(args,"kind"))) throw new InvalidDataException("Invalid notification kind");
            var reply=Wire.Call(msg,cancel.Token);
            if(!cancel.IsCancellationRequested) Send(id,"result",O("isError",reply.ContainsKey("error"),"content",new[]{O("type","text","text",Wire.Json(reply))}));
        } catch(Exception ex) {
            if(!cancel.IsCancellationRequested) Send(id,"result",O("isError",true,"content",new[]{O("type","text","text",ex.Message)}));
        } finally {CancellationTokenSource removed;pending.TryRemove(Wire.Json(id),out removed);}
    }
    public static void Run() {
        var stop=new CancellationTokenSource();
        Task.Run(()=>Delivery.Run(stop.Token));
        string line;
        while((line=Console.ReadLine())!=null) {
            D msg;try {msg=Wire.Parse(line);}catch{Send(null,"error",O("code",-32700,"message","Invalid JSON"));continue;}
            if(msg==null || Wire.S(msg,"jsonrpc")!="2.0") {Send(null,"error",O("code",-32600,"message","Invalid Request"));continue;}
            var id=Wire.Get(msg,"id"); var p=Wire.Get(msg,"params") as D;
            string method=Wire.S(msg,"method");
            if(id==null) {
                CancellationTokenSource c;
                if(method=="notifications/cancelled" && pending.TryGetValue(Wire.Json(Wire.Get(p,"requestId")),out c)) c.Cancel();
                continue;
            }
            switch(method) {
            case "initialize": string version=Wire.S(p,"protocolVersion");
                if(!new[]{"2025-11-25","2025-06-18","2025-03-26","2024-11-05"}.Contains(version)) version="2025-11-25";
                Send(id,"result",O("protocolVersion",version,"capabilities",O("tools",O()),"serverInfo",O("name","codex-passport","version","1.0")));break;
            case "ping": Send(id,"result",O());break;
            case "tools/list": Send(id,"result",O("tools",Tools()));break;
            case "tools/call": var cancel=new CancellationTokenSource();
                if(pending.TryAdd(Wire.Json(id),cancel)) Task.Run(()=>Invoke(id,p,cancel));
                else Send(id,"error",O("code",-32600,"message","Duplicate request id"));break;
            default: Send(id,"error",O("code",-32601,"message","Method not found"));break;
            }
        }
        foreach(var c in pending.Values) c.Cancel();
        stop.Cancel();
    }
}
}
