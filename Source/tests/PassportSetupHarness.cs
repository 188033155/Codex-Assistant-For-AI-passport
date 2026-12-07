using System;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace Passport {
internal static class SetupHarness {
    static void Check(bool result,string name) { if(!result) throw new Exception(name); }

    static int Submit(string prefix,string pin,string origin) {
        var request=(HttpWebRequest)WebRequest.Create(prefix+"pair");
        request.Method="POST";request.ContentType="application/x-www-form-urlencoded";
        request.Headers["Origin"]=origin;
        byte[] form=Encoding.UTF8.GetBytes("ssid=Test%20LAN&password=test-only&pin="+pin);
        request.ContentLength=form.Length;
        using(var body=request.GetRequestStream()) body.Write(form,0,form.Length);
        try { using(var response=(HttpWebResponse)request.GetResponse()) return (int)response.StatusCode; }
        catch(WebException e) { using(var response=(HttpWebResponse)e.Response) return (int)response.StatusCode; }
    }

    static void WebSetup() {
        var probe=new TcpListener(IPAddress.Loopback,0);probe.Start();
        string prefix="http://localhost:"+((IPEndPoint)probe.LocalEndpoint).Port+"/";probe.Stop();
        string origin=prefix.TrimEnd('/');int writes=0;
        using(var ready=new ManualResetEvent(false)) {
            var server=Task.Run(()=>UsbSetup.Serve(prefix,"012345",(ssid,password)=>{
                Check(ssid=="Test LAN" && password=="test-only","form values");
                var lines=new Queue<string>(++writes==1 ? new[]{"boot", "DOT-INVALID"} : new[]{"boot", "DOT-PAIRED"});
                return UsbSetup.Exchange(cmd=>Check(cmd=="DOT1 test","wire command"),()=>lines.Dequeue(),"DOT1 test","DOT-PAIRED");
            },()=>ready.Set()));
            Check(ready.WaitOne(4000),"web server start");
            using(var web=new WebClient()) { web.Encoding=Encoding.UTF8; Check(web.DownloadString(prefix).Contains("六位配网码"),"form"); }
            Check(Submit(prefix,"000000",origin)==403,"wrong pin");
            Check(Submit(prefix,"012345","https://elsewhere.invalid")==403,"wrong origin");
            Check(writes==0,"no USB write without consent code");
            Check(Submit(prefix,"012345",origin)==503,"rejected USB settings");
            Check(Submit(prefix,"012345",origin)==200 && server.Result && writes==2,"acknowledged USB write");
        }
    }

    static void Recovery() {
        var box=new Outbox();var cards=new List<Card>();
        var msg=new Card{Thread=Guid.NewGuid().ToString("D"),Folder="test",Profile="profile A",Source="test",Transcript="测试"};
        box.Save(msg);
        Check(box.Take("profile B",cards).Count==0,"profile isolation");
        Check(Wire.S(box.Take("profile A",cards),"thread")==msg.Thread,"original route");
        Check(new Outbox().Take("profile A",cards).Count==0,"no duplicate after restart");
        var path=Path.Combine(Wire.Home,"outbox",msg.Id+".sending");
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddMinutes(-3));
        Check(box.Take("profile A",cards).Count==0 && cards.Count==1 && cards[0].Transcript==msg.Transcript,"uncertain delivery requires review");
        box.Save(cards[0]);box.Reviewed(cards[0].Id);
        Check(Wire.S(box.Take("profile A",cards),"id")==msg.Id,"explicit retry");
        box.Finish(msg.Id,"queued",false);
        var queued=Path.ChangeExtension(path,"queued");
        Check(File.Exists(queued),"queue receipt survives service restart");
        File.SetLastWriteTimeUtc(queued,DateTime.UtcNow.AddMinutes(-1));
        var inspect=new Outbox().Take("profile A",cards);
        Check(Equals(inspect["inspect"],true) && Wire.S(inspect,"id")==msg.Id,"reconnect checks receipt");
        box.Finish(msg.Id,"received",true);
        Check(!File.Exists(queued) && box.Take("profile A",cards).Count==0,"delivered once");
    }

    static void IdleMessages() {
        var inbox=new Inbox(); string thread=Guid.NewGuid().ToString("D");
        var target=Wire.Obj("thread",thread,"profile","A","folder","project","source","one");
        inbox.Bind(target,true);
        Func<string,int,System.Collections.Generic.Dictionary<string,object>> sync=(cardId,index)=>inbox.Sync(cardId,index,true)["card"] as System.Collections.Generic.Dictionary<string,object>;
        var idle=sync("",-1); Check(Wire.S(idle,"kind")=="compose" && Equals(idle["voice"],true),"ready to dictate while idle");
        string id=Wire.S(idle,"id"); Check(inbox.BeginRecord(id),"start without completion");
        var other=Wire.Obj("kind","ask","text","Other chat?","source","two","options",new[]{"A","B"});
        inbox.Add(Wire.Obj("kind","done","source","one","text","Old result"),600);
        inbox.Add(Wire.Obj("kind","note","source","one","text","Old reminder"),600);
        inbox.Add(other,60); Check(Wire.S(sync("",-1),"id")==id,"incoming question must wait");
        Check(inbox.DraftReply(id,"first"),"first transcription");inbox.EndRecord(id);
        string first=Wire.S(sync("",-1),"id");
        var redo=sync(first,1);string replacement=Wire.S(redo,"id");
        Check(Wire.S(redo,"kind")=="compose" && inbox.BeginRecord(replacement),"redo wins over question");
        Check(inbox.DraftReply(replacement,"second"),"redo recognized");inbox.EndRecord(replacement);
        var revised=sync("",-1);string revisedId=Wire.S(revised,"id");
        Check(inbox.BeginRecord(revisedId),"directly hold again from preview");inbox.EndRecord(revisedId);
        Check(Wire.S(sync("",-1),"text")=="second","preserve preview on cancelled capture");
        Check(inbox.TakeReply("A").Count==0,"no premature send");
        var waiting=sync(revisedId,0);string waitingId=Wire.S(waiting,"id");
        Check(Wire.S(waiting,"text").Contains("等待 Codex 回应") && Equals(waiting["voice"],true),"send goes directly to waiting");
        int next;Check(inbox.SpeechPart(waitingId,0,out next)==null,"waiting screen stays silent");
        Check(Wire.S(sync(revisedId,0),"id")==waitingId && Wire.S(sync("",-1),"id")==waitingId,"wait survives duplicate sync and reconnect");
        var message=inbox.TakeReply("A");Check(Wire.S(message,"thread")==thread && Wire.S(message,"text")=="second","correct target and corrected text");
        sync(revisedId,0);
        Check(inbox.TakeReply("A").Count==0,"repeat confirmation cannot resend");
        inbox.FinishReply(Wire.S(message,"id"),"received");
        Check(inbox.BeginRecord(waitingId),"can speak again while waiting");inbox.EndRecord(waitingId);
        var fresh=inbox.Add(Wire.Obj("kind","done","source","one","text","Fresh reply"),60);
        Check(Wire.S(sync("",-1),"id")==fresh.Id && inbox.SpeechPart(fresh.Id,0,out next)=="Fresh reply","new reply appears and can be read aloud");
        Check(Wire.S(sync(fresh.Id,-1),"id")==waitingId,"no old results after new response");
        var queued=sync(waitingId,-1);Check(Wire.S(queued,"text")=="Other chat?","explicitly open an outstanding question");
        var answered=sync(Wire.S(queued,"id"),0);
        Check(Wire.S(answered,"text")=="正在等待 Codex 回应。","choice also returns to waiting");
        var returned=sync("",-1);
        string again=Wire.S(returned,"id"); Check(inbox.BeginRecord(again) && inbox.DraftReply(again,"cancel me"),"cancel fixture");inbox.EndRecord(again);
        var cancelled=sync(Wire.S(sync("",-1),"id"),2);
        Check(Wire.S(cancelled,"kind")=="compose" && inbox.TakeReply("A").Count==0,"cancel without sending");
        Check(new Inbox().Sync("",-1,true)["card"]!=null,"destination persists across restart");
    }

    static void SpeechProviders() {
        var text=new StringBuilder(); var levels=new RecordingLevel();
        Voice.AddCandidate(text,levels,"测试草稿",0.20f);
        Check(text.ToString()=="测试草稿" && levels.BelowConfidence==1,"preserve weak candidate for confirmation");
        byte[] body=Encoding.UTF8.GetBytes(Wire.Json(Wire.Obj("result",Wire.Obj("text","测试成功"))));
        byte[] partial=Doubao.Frame(0x90,1,body,0,body.Length);
        bool final; Check(Doubao.ParseResponse(partial,out final)=="测试成功" && !final,"intermediate ASR result");
        byte[] end=new byte[partial.Length+4]; Buffer.BlockCopy(partial,0,end,0,4);end[1]=0x93;
        for(int i=4;i<8;i++) end[i]=255;
        Buffer.BlockCopy(partial,4,end,8,partial.Length-4);
        Check(Doubao.ParseResponse(end,out final)=="测试成功" && final,"sequenced final ASR result");
        byte[] audio=Doubao.Frame(0x22,0,new byte[6400],0,6400);
        Check(audio[0]==0x11 && audio[1]==0x22 && audio[2]==1 && audio.Length>8,"final audio framing");
        end[11]^=1;
        try {Doubao.ParseResponse(end,out final);throw new Exception("ASR length accepted");} catch(InvalidDataException) { }
    }

    static void DeliveryReceipts() {
        string thread=Guid.NewGuid().ToString("D"),folder=Directory.GetCurrentDirectory();
        var id=Guid.NewGuid();string text="确认后的中文";
        var msg=Wire.Obj("thread",thread,"folder",folder,"id",id.ToString("N"),"text",text);
        var input=new[]{Wire.Obj("type","text","text",text)};
        var entry=Wire.Obj("clientUserMessageId",id.ToString("D"),"input",input,"id","queue1");
        bool queued=false,received=false;int count=0;
        Func<string,Dictionary<string,object>,Dictionary<string,object>> call=(method,args)=>{
            if(method=="thread/read") return Wire.Obj("thread",Wire.Obj("id",thread,"cwd",folder));
            Check(Wire.S(args,"threadId")==thread,"exact route");
            if(method=="thread/queue/list") return Wire.Obj("data",queued?new[]{entry}:new object[0]);
            if(method=="thread/turns/list") return Wire.Obj("data",received?new[]{Wire.Obj("items",new[]{Wire.Obj("type","userMessage","clientId",id.ToString("D"),"content",input)})}:new object[0]);
            Check(method=="thread/queue/add" && Wire.S(args,"clientUserMessageId")==id.ToString("D") && Delivery.SameText(args["input"],text),"enqueue exact text");
            ++count;queued=true;return Wire.Obj("queuedSubmission",entry);
        };
        Check(Delivery.Route(msg,call,false)=="queued" && Delivery.Route(msg,call,false)=="queued" && count==1,"retry while pending");
        queued=false;received=true;
        Check(Delivery.Route(msg,call,true)=="received" && Delivery.Route(msg,call,false)=="received" && count==1,"restart after receipt");
        msg["thread"]=Guid.NewGuid().ToString("D");
        try {Delivery.Route(msg,call,false);throw new Exception("cross-thread send");} catch(InvalidDataException) { }
        Check(count==1,"no cross-thread submission");
    }

    public static int Main() { WebSetup(); Recovery(); IdleMessages(); SpeechProviders(); DeliveryReceipts(); Console.WriteLine("USB, outbox, idle voice, ASR and delivery receipts: PASS");return 0; }
}
}
