using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal static class Doubao {
    const int MaxResponse=1048576;
    const int PacketBytes=6400; // 200 ms, mono PCM16 at 16 kHz.
    static readonly Uri Endpoint=new Uri("wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_nostream");
    static string KeyPath {get {return Path.Combine(Wire.Home,"doubao.key");}}
    public static bool Enabled {get {return File.Exists(KeyPath);}}

    internal static byte[] Frame(byte message,byte serialization,byte[] payload,int offset,int count) {
        using(var packed=new MemoryStream()) {
            using(var zip=new GZipStream(packed,CompressionMode.Compress,true)) zip.Write(payload,offset,count);
            byte[] data=packed.ToArray();
            byte[] output=new byte[8+data.Length];
            output[0]=0x11; output[1]=message; output[2]=(byte)((serialization<<4)|1);
            Buffer.BlockCopy(BitConverter.GetBytes(IPAddress.HostToNetworkOrder(data.Length)),0,output,4,4);
            Buffer.BlockCopy(data,0,output,8,data.Length);
            return output;
        }
    }
    internal static string ParseResponse(byte[] packet,out bool final) {
        if(packet.Length<8 || packet[0]>>4!=1) throw new InvalidDataException("ASR frame header");
        int offset=(packet[0]&15)*4, type=packet[1]>>4, flags=packet[1]&15;
        final=(flags&2)!=0;
        if(offset<4 || offset>packet.Length-4) throw new InvalidDataException("ASR header length");
        if(type==15) throw new InvalidDataException("ASR error "+IPAddress.NetworkToHostOrder(BitConverter.ToInt32(packet,offset)));
        if(type!=9 || (flags&~3)!=0) throw new InvalidDataException("Unexpected ASR response");
        if((flags&1)!=0) offset+=4;
        if(offset>packet.Length-4) throw new InvalidDataException("ASR sequence length");
        int length=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(packet,offset));offset+=4;
        if(length<0 || length!=packet.Length-offset || length>MaxResponse) throw new InvalidDataException("ASR payload length");
        if(length==0) return "";
        int compression=packet[2]&15;
        if((packet[2]>>4)!=1 || compression>1) throw new InvalidDataException("ASR encoding");
        using(var input=new MemoryStream(packet,offset,length,false))
        using(var payload=new MemoryStream()) {
            Stream reader=input;
            if(compression==1) reader=new GZipStream(input,CompressionMode.Decompress);
            using(reader) {
                var chunk=new byte[4096]; int read;
                while((read=reader.Read(chunk,0,chunk.Length))>0) {
                    if(payload.Length+read>MaxResponse) throw new InvalidDataException("ASR response too large");
                    payload.Write(chunk,0,read);
                }
            }
            var json=Wire.Parse(Encoding.UTF8.GetString(payload.ToArray()));
            var result=Wire.Get(json,"result");
            if(result is D) return Wire.S((D)result,"text");
            var list=result as IList;
            if(list==null) return "";
            var text=new StringBuilder();
            foreach(var entry in list) text.Append(Wire.S(entry as D,"text"));
            return text.ToString();
        }
    }
    static async Task<string> ReadResult(ClientWebSocket socket,CancellationToken token) {
        var buffer=new byte[8192]; string last="";
        for(;;) using(var message=new MemoryStream()) {
            WebSocketReceiveResult part;
            do {
                part=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token).ConfigureAwait(false);
                if(part.MessageType!=WebSocketMessageType.Binary || message.Length+part.Count>MaxResponse) throw new InvalidDataException("Incomplete ASR response");
                message.Write(buffer,0,part.Count);
            } while(!part.EndOfMessage);
            bool final;string text=ParseResponse(message.ToArray(),out final);
            if(!String.IsNullOrWhiteSpace(text)) last=text;
            if(final) return last.Trim();
        }
    }
    static async Task<string> Run(byte[] pcm,string key,CancellationToken token) {
        using(var socket=new ClientWebSocket()) {
            socket.Options.SetRequestHeader("X-Api-Key",key);
            socket.Options.SetRequestHeader("X-Api-Resource-Id","volc.seedasr.sauc.duration");
            socket.Options.SetRequestHeader("X-Api-Request-Id",Guid.NewGuid().ToString("D"));
            await socket.ConnectAsync(Endpoint,token).ConfigureAwait(false);
            var config=Wire.Obj("user",Wire.Obj("uid","passport"),"audio",Wire.Obj("format","pcm","codec","raw","rate",16000,"bits",16,"channel",1,"language","zh-CN"),"request",Wire.Obj("model_name","bigmodel","enable_itn",true,"enable_punc",true,"result_type","full"));
            var json=Encoding.UTF8.GetBytes(Wire.Json(config));
            await socket.SendAsync(new ArraySegment<byte>(Frame(0x10,1,json,0,json.Length)),WebSocketMessageType.Binary,true,token).ConfigureAwait(false);
            var result=ReadResult(socket,token);
            try {
                for(int pos=0;pos<pcm.Length;pos+=PacketBytes) {
                    if(result.IsCompleted) return await result.ConfigureAwait(false);
                    int count=Math.Min(PacketBytes,pcm.Length-pos);
                    bool last=pos+count==pcm.Length;
                    var frame=Frame((byte)(last?0x22:0x20),0,pcm,pos,count);
                    await socket.SendAsync(new ArraySegment<byte>(frame),WebSocketMessageType.Binary,true,token).ConfigureAwait(false);
                    if(!last) await Task.Delay(200,token).ConfigureAwait(false);
                }
                return await result.ConfigureAwait(false);
            } finally {socket.Abort();try {awaitResultAfterAbort(result);} catch(Exception) {}}
        }
    }
    static void awaitResultAfterAbort(Task<string> result) {
        // Observe read failures when the outgoing side fails first.
        if(result.IsFaulted) {var ignored=result.Exception;}
        else if(!result.IsCompleted) result.ContinueWith(t=>{var ignored=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
    }
    public static string Transcribe(byte[] pcm) {
        var secret=ProtectedData.Unprotect(File.ReadAllBytes(KeyPath),null,DataProtectionScope.LocalMachine);
        try {
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(50)))
                return Run(pcm,Encoding.UTF8.GetString(secret),timeout.Token).GetAwaiter().GetResult();
        } finally {Array.Clear(secret,0,secret.Length);}
    }
}
}
