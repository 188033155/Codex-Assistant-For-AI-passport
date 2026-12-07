using System;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Security.AccessControl;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal sealed class Bridge : IDisposable {
    readonly Inbox inbox=new Inbox();
    readonly D settings=Wire.Settings();
    readonly SemaphoreSlim slots=new SemaphoreSlim(8);
    readonly TcpListener listener;
    readonly X509Certificate2 cert;
    readonly PipeSecurity acl=new PipeSecurity();
    volatile bool stopped;
    NamedPipeServerStream waiting;
    readonly object lifecycle=new object();
    public Bridge() {
        cert=new X509Certificate2(Convert.FromBase64String(Wire.S(settings,"pfx")),Wire.S(settings,"password"),X509KeyStorageFlags.DefaultKeySet);
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(Wire.S(settings,"sid")),PipeAccessRights.ReadWrite,AccessControlType.Allow));
        IPAddress bind=IPAddress.Parse(Environment.GetEnvironmentVariable("PASSPORT_BIND") ?? "0.0.0.0");
        listener=new TcpListener(bind,Wire.Port);
    }
    public void Start() {
        listener.Start();
        Task.Run((Action)Devices); Task.Run((Action)Locals);
    }
    public void Dispose() {
        lock(lifecycle) { stopped=true; listener.Stop(); if(waiting!=null) waiting.Dispose(); }
    }
    void Devices() {
        while(!stopped) {
            TcpClient client;
            try {client=listener.AcceptTcpClient();} catch(SocketException){if(stopped)return; throw;}
            if(!slots.Wait(0)) {client.Close(); continue;}
            Task.Run(()=>{ try {Device(client);} catch(Exception) {} finally {client.Close(); slots.Release();} });
        }
    }
    static bool Matches(string input,string secret) {
        if(input.Length!=secret.Length) return false;
        int difference=0; for(int i=0;i<input.Length;i++) difference|=input[i]^secret[i];
        return difference==0;
    }
    void Device(TcpClient client) {
        client.ReceiveTimeout=12000; client.SendTimeout=12000; client.NoDelay=true;
        var deviceAddress=((IPEndPoint)client.Client.RemoteEndPoint).Address;
        using(var ssl=new SslStream(client.GetStream(),false)) {
            ssl.AuthenticateAsServer(cert,false,SslProtocols.Tls12,false);
            while(!stopped) {
                var msg=Wire.Read(ssl,2048);
                if(!Matches(Wire.S(msg,"key"),Wire.S(settings,"key"))) return;
                var id=Wire.S(msg,"id");
                switch(Wire.S(msg,"op")) {
                case "sync":
                    if(!(Wire.Get(msg,"index") is int)) return;
                    Wire.Write(ssl,inbox.Sync(id,(int)msg["index"],Equals(Wire.Get(msg,"version"),2))); break;
                case "audio":
                    int next; var offset=Wire.Get(msg,"offset");
                    int start=offset is int ? (int)offset : 0;
                    object requestedRate=Wire.Get(msg,"speechRate");
                    byte[] audio=Inbox.SpeakAtRate(inbox.SpeechPart(id,start,out next),requestedRate is int ? (int)requestedRate : 100);
                    bool chime=start==0 && audio.Length<=2000000-ReplyChime.Pcm.Length && inbox.TakeReplyChime(id,deviceAddress);
                    Wire.Write(ssl,Wire.Obj("bytes",audio.Length+(chime ? ReplyChime.Pcm.Length : 0),"next",next));
                    if(chime) ssl.Write(ReplyChime.Pcm,0,ReplyChime.Pcm.Length);
                    if(audio.Length>0) ssl.Write(audio,0,audio.Length);
                    ssl.Flush(); break;
                case "record":
                    Voice.Receive(ssl,inbox,id); break;
                default:return;
                }
            }
        }
    }
    void Locals() {
        while(!stopped) {
            NamedPipeServerStream pipe;
            lock(lifecycle) {
                if(stopped) return;
                pipe=new NamedPipeServerStream(Wire.Pipe,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,acl);
                waiting=pipe;
            }
            try { pipe.WaitForConnection(); } catch(ObjectDisposedException) {return;} catch(IOException) {pipe.Dispose();continue;}
            lock(lifecycle) {waiting=null;}
            Task.Run(()=>{using(pipe) {try {Local(pipe);} catch(Exception) {}}});
        }
    }
    void Local(NamedPipeServerStream pipe) {
        var msg=Wire.Read(pipe,2*1024*1024);
        D reply;
        try {
            if(Wire.S(msg,"op")=="online") reply=inbox.Status();
            else if(Wire.S(msg,"op")=="speech_status") {
                reply=new D(Voice.LastCapture);
                reply["configuredProvider"]=Doubao.Enabled ? "doubao" : "windows";
            }
            else if(Wire.S(msg,"op")=="bind_voice") {inbox.Bind(msg,Equals(Wire.Get(msg,"replace"),true));reply=Wire.Obj("ok",true);}
            else if(Wire.S(msg,"op")=="take_reply") reply=Wire.Obj(); // Older MCP workers use exec resume.
            else if(Wire.S(msg,"op")=="take_reply_v2") reply=inbox.TakeReply(Wire.S(msg,"profile"));
            else if(Wire.S(msg,"op")=="finish_reply") {inbox.FinishReply(Wire.S(msg,"id"),Equals(Wire.Get(msg,"accepted"),true)?"received":"review");reply=Wire.Obj();}
            else if(Wire.S(msg,"op")=="finish_reply_v2") {inbox.FinishReply(Wire.S(msg,"id"),Wire.S(msg,"state"),Equals(Wire.Get(msg,"inspect"),true));reply=Wire.Obj();}
            else if(Wire.S(msg,"op")=="review_reply") reply=inbox.Review(Wire.S(msg,"profile"),Wire.S(msg,"thread"));
            else if(Wire.S(msg,"op")=="retry_review") reply=Wire.Obj("ok",inbox.Retry(Wire.S(msg,"profile"),Wire.S(msg,"thread"),Wire.S(msg,"id")));
            else {
                bool ask=Wire.Get(msg,"wait") is int;
                if(ask && !inbox.Online) throw new InvalidOperationException("设备离线，请在电脑回答");
                var card=inbox.Add(msg,ask?Math.Min(180,Math.Max(1,(int)msg["wait"])):7200);
                if(card.HookOpen) {
                    var ended=pipe.ReadAsync(new byte[1],0,1);
                    reply=Wire.Obj("voiceText",inbox.WaitForVoice(card,()=>ended.IsCompleted || stopped));
                } else if(!ask) reply=Wire.Obj("status","queued");
                else {
                    try {
                        var ended=pipe.ReadAsync(new byte[1],0,1);
                        int n=inbox.Wait(card,()=>ended.IsCompleted || stopped);
                        reply=n<0 ? Wire.Obj("error","等待已结束，未收到选择") : Wire.Obj("index",n,"choice",card.Options[n]);
                    } finally {inbox.Remove(card);}
                }
            }
        } catch(Exception e) { reply=Wire.Obj("error",e.Message); }
        Wire.Write(pipe,reply);
    }
}
internal sealed class PassportService : ServiceBase {
    Bridge bridge;
    public PassportService() {ServiceName="CodexPassport";}
    protected override void OnStart(string[] args) {bridge=new Bridge(); bridge.Start();}
    protected override void OnStop() {bridge.Dispose();}
}
}
