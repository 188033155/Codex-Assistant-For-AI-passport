using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.ServiceProcess;
using System.Security.Principal;
using D=System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal static class Program {

    internal static D Hook(D h,CancellationToken token) {
        Func<D,D> Post=request=>Wire.Call(request,token);
        string type=Wire.S(h,"hook_event_name"),folder=Wire.S(h,"cwd").TrimEnd('\\','/');
        string thread=Wire.S(h,"session_id");
        string origin=Path.GetFileName(folder)+" / "+thread.Substring(0,Math.Min(thread.Length,8));
        if(type=="UserPromptSubmit") {
            Guid id;
            if(Guid.TryParse(thread,out id)) Post(Wire.Obj("op","bind_voice","thread",id.ToString("D"),"source",origin,"folder",Wire.S(h,"cwd"),"profile",Delivery.Profile));
            return Wire.Obj("hookSpecificOutput",Wire.Obj("hookEventName",type,"additionalContext","For ordinary questions with 2–5 options, use the passport_ask MCP tool and use its returned choice. Report failures with passport_notify. If unavailable, ask in chat."));
        }
        if(type=="Interrupt") {Post(Wire.Obj("kind","note","text","当前回合已中断。","source",origin));return Wire.Obj();}
        if(type=="PermissionRequest") {
            string tool=Wire.S(h,"tool_name"), detail=Wire.Json(Wire.Get(h,"tool_input"));
            if(tool.IndexOf("passport",StringComparison.OrdinalIgnoreCase)>=0) return Wire.Obj();
            if(!(bool)Post(Wire.Obj("op","online"))["online"]) return Wire.Obj();
            bool full=Encoding.UTF8.GetByteCount(detail)+Encoding.UTF8.GetByteCount(tool)<1000;
            string[] choices=full ? new[]{"回电脑审阅","拒绝本次","允许本次"} : new[]{"回电脑审阅","拒绝本次"};
            var ans=Post(Wire.Obj("kind","ask","source",origin,"text",tool+"\n"+detail,"options",choices,"wait",45));
            var index=Wire.Get(ans,"index");
            if(index is int && ((int)index==1 || ((int)index==2 && full))) return Wire.Obj("hookSpecificOutput",Wire.Obj("hookEventName",type,"decision",Wire.Obj("behavior",(int)index==1?"deny":"allow")));
        }
        if(type=="Stop") {
            string text=Wire.S(h,"last_assistant_message"); if(string.IsNullOrWhiteSpace(text)) text="本回合已结束。";
            var msg=Wire.Obj("kind","done","source",origin,"text",text);
            var device=Post(Wire.Obj("op","online"));
            Guid session;
            if(Guid.TryParse(thread,out session)) { msg["thread"]=session.ToString("D");msg["folder"]=Wire.S(h,"cwd");msg["profile"]=Delivery.Profile; }
            if(!Equals(Wire.Get(device,"voice"),true) && !Equals(Wire.Get(h,"stop_hook_active"),true) && (bool)device["online"]) {
                msg["options"]=new[]{"收好结果","概括改动","说明下一步"};msg["wait"]=35;
                var ans=Post(msg); var n=Wire.Get(ans,"index");
                if(n is int && (int)n>0) return Wire.Obj("decision","block","reason",(int)n==1?"用户在设备上选择：请用中文简要概括刚才的改动。":"用户在设备上选择：请说明下一步可以做什么。");
                if(n is int) return Wire.Obj();
                msg.Remove("options");msg.Remove("wait");
            }
            if(Equals(Wire.Get(device,"voice"),true) && msg.ContainsKey("thread") && !Equals(Wire.Get(h,"stop_hook_active"),true)) msg["voiceWait"]=true;
            string answer=Wire.S(Post(msg),"voiceText");
            if(answer.Length>0) return Wire.Obj("decision","block","reason","用户在设备上确认了以下回复：\n"+answer);
        }
        return Wire.Obj();
    }
    public static int Main(string[] args) {
        string mode=args.FirstOrDefault()??"service";
        try {
            if (mode!="service") {Console.InputEncoding=new UTF8Encoding(false); Console.OutputEncoding=new UTF8Encoding(false); }
            switch(mode) {
            case "service": ServiceBase.Run(new PassportService()); break;
            case "init": Wire.Init(args.Length>1 ? args[1] : WindowsIdentity.GetCurrent().User.Value); break;
            case "console": using(var b=new Bridge()) {b.Start();Console.WriteLine("READY");Console.ReadLine();} break;
            case "mcp": Mcp.Run();break;
            case "status":
                var health=Wire.Call(Wire.Obj("op","online"),CancellationToken.None);
                var speech=Wire.Call(Wire.Obj("op","speech_status"),CancellationToken.None);
                Console.WriteLine(Wire.Json(Wire.Obj("online",Wire.Get(health,"online"),"voice",Wire.Get(health,"voice"),
                    "provider",Wire.S(speech,"configuredProvider"))));break;
            case "delivery": Delivery.Run(CancellationToken.None);break;
            case "bind-voice":
                Guid target;
                if(args.Length!=3 || !Guid.TryParseExact(args[1],"D",out target) || !Directory.Exists(args[2])) return 2;
                string cwd=Path.GetFullPath(args[2]);
                var bound=Wire.Call(Wire.Obj("op","bind_voice","replace",true,"thread",target.ToString("D"),"folder",cwd,"profile",Delivery.Profile,"source",new DirectoryInfo(cwd).Name+" / "+target.ToString("N").Substring(0,8)),CancellationToken.None);
                return Equals(Wire.Get(bound,"ok"),true) ? 0 : 1;
            case "pair-web": return UsbSetup.Run(args[1],System.Net.IPAddress.Parse(args[2]));
            case "hook": Console.WriteLine(Wire.Json(Hook(Wire.Parse(Console.In.ReadToEnd()),CancellationToken.None)));break;
            case "pair-info": var s=Wire.Settings();Console.WriteLine(Wire.Json(Wire.Obj("cert",s["cert"],"key",s["key"])));break;
            default: return 2;
            }
            return 0;
        } catch(Exception e) {
            if(mode=="hook") {Console.WriteLine("{}");return 0;}
            Console.Error.WriteLine(e.GetType().Name+" "+e.Message);return 1;
        }
    }
}
}
