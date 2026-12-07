using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Text;
using System.Xml;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections;
using System.Speech.Synthesis;
using System.Speech.AudioFormat;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal sealed class Card {
    public string Id=Guid.NewGuid().ToString("N");
    public string Kind, Source, Text, Thread, Folder, Transcript, Profile;
    public bool Voice { get { return !String.IsNullOrEmpty(Thread); } }
    public bool Draft { get { return Transcript!=null; } }
    public string[] Options;
    public Card Awaiting;
    public bool HookOpen;
    public bool Deferred;
    public string ConfirmedText;
    public readonly HashSet<IPAddress> ChimedDevices=new HashSet<IPAddress>();
    public int Answer=-2;
    public DateTime Until;
    public D View() { return Wire.Obj("id",Id,"kind",Kind,"source",Source,"text",Wire.Clip(Draft ? Transcript : Text,1250),"voice",Voice,"options",Options); }
}
internal sealed class Inbox {
    readonly object gate=new object();
    readonly List<Card> items=new List<Card>();
    readonly Outbox outgoing=new Outbox();
    readonly string bindingFile=Path.Combine(Wire.Home,"voice-target.json");
    Card idle, composing, waiting;
    string recordingId;
    public Inbox() {
        if(File.Exists(bindingFile)) idle=VoiceTarget(Wire.Parse(File.ReadAllText(bindingFile)));
    }

    static Card VoiceTarget(D route) {
        Guid thread;
        if(!Guid.TryParseExact(Wire.S(route,"thread"),"D",out thread) ||
           String.IsNullOrWhiteSpace(Wire.S(route,"profile")) || String.IsNullOrWhiteSpace(Wire.S(route,"folder"))) return null;
        return new Card{Kind="compose",Thread=thread.ToString("D"),Folder=Wire.S(route,"folder"),
            Profile=Wire.S(route,"profile"),Source=Wire.Clip(Wire.S(route,"source"),90),
            Text="主动留言：长按 OK 说话，松开后核对文字。",Options=new string[0],Until=DateTime.MaxValue};
    }

    public void Bind(D route,bool replace) {
        lock(gate) {
            if(idle!=null && !replace) return;
            var target=VoiceTarget(route);
            if(target==null) throw new InvalidDataException("Invalid voice target");
            if(idle!=null && idle.Thread==target.Thread && idle.Profile==target.Profile && idle.Folder==target.Folder) return;
            var data=Wire.Obj("thread",target.Thread,"folder",target.Folder,"profile",target.Profile,"source",target.Source);
            string temp=bindingFile+".tmp";
            File.WriteAllText(temp,Wire.Json(data),new UTF8Encoding(false));
            if(File.Exists(bindingFile)) File.Replace(temp,bindingFile,null); else File.Move(temp,bindingFile);
            idle=target;
            waiting=null;
        }
    }

    Card Displayed() {
        var visible=items.Where(c=>waiting==null || !c.Deferred || !voiceDevice);
        return composing ?? items.FirstOrDefault(c=>c.Draft) ?? visible.FirstOrDefault(c=>c.Options.Length>0)
            ?? visible.FirstOrDefault() ?? (voiceDevice ? waiting ?? idle : null);
    }

    // Called under gate after the reply is accepted, before any new Codex card can arrive.
    void WaitForResponse(Card reply) {
        foreach(var card in items) {
            if(card.Draft) continue; // Keep delivery failures available for review.
            if(card.Options.Length>0) card.Deferred=true;
            else card.Answer=-1; // Also wake the Stop hook for a retired completion.
        }
        items.RemoveAll(c=>!c.Draft && c.Options.Length==0);
        var route=reply.Voice ? reply : idle;
        waiting=new Card { Kind="compose",Text=items.Any(c=>c.Deferred)
                ? "正在等待 Codex 回应。短按 OK 查看待答问题。" : "正在等待 Codex 回应。",
            Source=route==null ? reply.Source : route.Source,Thread=route==null ? null : route.Thread,
            Folder=route==null ? null : route.Folder,Profile=route==null ? null : route.Profile,
            Options=new string[0],Until=DateTime.MaxValue };
    }
    public D Status() {
        lock(gate) {
            Purge(); var card=Displayed();
            return Wire.Obj("online",Online,"voice",VoiceDevice,"kind",card==null ? "" : card.Kind,
                "canRecord",card!=null && card.Voice,"draft",card!=null && card.Draft,"recording",recordingId!=null);
        }
    }
    bool voiceDevice;
    DateTime seen=DateTime.MinValue;
    public bool VoiceDevice { get { lock(gate) return voiceDevice && Online; } }
    public bool Online { get { lock(gate) return DateTime.UtcNow-seen<TimeSpan.FromSeconds(10); } }
    public Card Add(D msg,int seconds) {
        string kind=Wire.S(msg,"kind"), text=Wire.S(msg,"text").Trim(), source=Wire.S(msg,"source").Trim();
        if(!new[]{"ask","done","failed","note"}.Contains(kind) || text.Length==0) throw new InvalidDataException("Missing status or text");
        var list=Wire.Get(msg,"options") as IList;
        var opts=list==null ? new string[0] : list.Cast<object>().Select(x=>x as string).ToArray();
        if(opts.Length>5 || opts.Length==1 || (kind=="ask" && opts.Length<2) || opts.Any(x=>string.IsNullOrWhiteSpace(x)||Encoding.UTF8.GetByteCount(x)>150) || opts.Distinct().Count()!=opts.Length) throw new InvalidDataException("Use 2–5 distinct, short choices");
        Guid thread;
        string route=kind=="done" && Guid.TryParse(Wire.S(msg,"thread"),out thread) ? thread.ToString("D") : null;
        var c=new Card{Kind=kind,Text=text,Thread=route,Folder=Wire.S(msg,"folder"),Profile=Wire.S(msg,"profile"),Source=Wire.Clip(source.Length==0?"Codex":source,90),Options=opts,Until=DateTime.UtcNow.AddSeconds(seconds)};
        c.HookOpen=c.Voice && Equals(Wire.Get(msg,"voiceWait"),true);
        lock(gate) {
            if(c.Voice && idle==null && VoiceTarget(msg)!=null) Bind(msg,false);
            Purge();
            if(items.Count>=64) {
                Card old=items.FirstOrDefault(x=>x.Options.Length==0 && x!=composing);
                if(old==null) throw new InvalidOperationException("Device inbox full");
                items.Remove(old);
            }
            items.Add(c);
        }
        return c;
    }
    void Purge() { items.RemoveAll(x=>x!=composing && x.Until<=DateTime.UtcNow); }
    public void Remove(Card c) { lock(gate) items.Remove(c); }
    public D Sync(string id,int index,bool voiceCapable) {
        lock(gate) {
            seen=DateTime.UtcNow; voiceDevice=voiceCapable; Purge();
            var old=items.Find(c=>c.Id==id) ?? (composing!=null && composing.Id==id ? composing : null);
            if(old!=null && ((old.Options.Length==0 && index==-1)||(index>=0 && index<old.Options.Length))) {
                if(old.Draft && index==0) {
                    if(old.Awaiting!=null && old.Awaiting.HookOpen) old.Awaiting.ConfirmedText=old.Transcript;
                    else outgoing.Save(old);
                }
                if(old.Draft && old.Kind=="failed") outgoing.Reviewed(old.Id);
                old.Answer=index; items.Remove(old);
                if(composing==old) composing=null;
                if(old.Draft && index==1) composing=new Card{Kind="compose",Source=old.Source,Thread=old.Thread,Folder=old.Folder,Profile=old.Profile,Awaiting=old.Awaiting,Text="重新录音：长按 OK 说话。短按 OK 取消。",Options=new string[0],Until=DateTime.MaxValue};
                if(voiceDevice && (old.Draft ? index==0 : index>=0)) WaitForResponse(old);
                Monitor.PulseAll(gate);
            }
            if(waiting!=null && waiting.Id==id && index==-1) waiting=null;
            if(idle!=null && idle.Id==id && index==-1) idle.Id=Guid.NewGuid().ToString("N");
            var next=Displayed();
            return Wire.Obj("card",next==null ? null : next.View());
        }
    }
    public int Wait(Card c,Func<bool> disconnected) {
        lock(gate) {
            while(c.Answer==-2 && c.Until>DateTime.UtcNow && !disconnected()) Monitor.Wait(gate,200);
            items.Remove(c); return c.Answer;
        }
    }
    public string WaitForVoice(Card c,Func<bool> disconnected) {
        lock(gate) {
            var end=DateTime.UtcNow.AddSeconds(40);
            try {
                while(c.ConfirmedText==null && c.Answer==-2 && DateTime.UtcNow<end && !disconnected()) Monitor.Wait(gate,200);
                return c.ConfirmedText;
            } finally { c.HookOpen=false; }
        }
    }
    public bool BeginRecord(string id) {
        lock(gate) {
            Purge(); var card=Displayed();
            if(recordingId!=null || card==null || card.Id!=id || !card.Voice) return false;
            recordingId=id; composing=card; return true;
        }
    }
    public void EndRecord(string id) {
        lock(gate) {
            if(recordingId!=id) return;
            recordingId=null;
            if(composing==waiting) composing=null;
        }
    }
    public bool DraftReply(string id,string text,bool uncertain=false) {
        lock(gate) {
            Purge(); var c=composing;
            if(c==null || c.Id!=id || recordingId!=id) return false;
            if(c==null || String.IsNullOrWhiteSpace(text)) return false;
            if(c.Kind=="failed") outgoing.Reviewed(c.Id);
            items.Remove(c);composing=new Card{Kind="ask",Source=c.Source,Thread=c.Thread,Folder=c.Folder,Profile=c.Profile,Awaiting=c.Awaiting ?? c,
                Text=c.Text,Transcript=text,Options=new[]{uncertain ? "请核对后发送" : "发送到原会话","重新录音","取消留言"},Until=DateTime.MaxValue};
            items.Insert(0,composing);
            return true;
        }
    }
    public D TakeReply(string profile) {
        lock(gate) {
            return outgoing.Take(profile,items);
        }
    }
    public D Review(string profile,string thread) {
        lock(gate) return outgoing.Review(profile,thread);
    }
    public bool Retry(string profile,string thread,string id) {
        lock(gate) {
            if(!outgoing.Retry(profile,thread,id)) return false;
            items.RemoveAll(c=>c.Id==id && c.Kind=="failed");
            if(composing!=null && composing.Id==id) composing=null;
            return true;
        }
    }
    public void FinishReply(string id,string state,bool inspect=false) {
        lock(gate) outgoing.Finish(id,state,inspect);
    }
    public string SpeechPart(string id,int start,out int next) {
        next=-1; string text;
        lock(gate) {
            var c=items.Find(x=>x.Id==id) ?? (composing!=null && composing.Id==id ? composing :
                waiting!=null && waiting.Id==id ? waiting : idle);
            if(c==null || c.Id!=id) return "";
            if(c.Kind=="compose") return null;
            text=c.Draft ? c.Transcript : c.Text;
        }
        if(start<0 || start>=text.Length) return "";
        int end=Math.Min(text.Length,start+72);
        if(end<text.Length) {
            int cut=text.LastIndexOfAny(new[]{'。','，','！','？','.',',','!','?','\n'},end-1,end-start);
            if(cut>=start+24) end=cut+1;
            if(char.IsHighSurrogate(text[end-1])) --end;
            next=end;
        }
        return text.Substring(start,end-start);
    }

    public bool TakeReplyChime(string id,IPAddress device) {
        lock(gate) {
            var card=items.Find(c=>c.Id==id);
            return card!=null && card.Kind=="done" && !card.Draft && card.ChimedDevices.Add(device);
        }
    }
    public static byte[] SpeakAtRate(string text,int percent) {
        // Existing devices treat zero bytes as a TTS failure. Standby cards are silent.
        if(text==null) return new byte[32];
        if(text.Length==0) return new byte[0];
        try {
            using(var voice=new SpeechSynthesizer()) using(var stream=new MemoryStream()) {
                var zh=voice.GetInstalledVoices().FirstOrDefault(v=>v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName=="zh");
                if(zh!=null) voice.SelectVoice(zh.VoiceInfo.Name);
                voice.SetOutputToAudioStream(stream,new SpeechAudioFormatInfo(16000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
                if(percent>=150 && percent<=300 && percent%50==0) {
                    const string ssml="http://www.w3.org/2001/10/synthesis";
                    var markup=new StringBuilder();
                    using(var xml=XmlWriter.Create(markup,new XmlWriterSettings{OmitXmlDeclaration=true})) {
                        xml.WriteStartElement("speak",ssml);
                        xml.WriteAttributeString("version","1.0");
                        xml.WriteAttributeString("xml","lang",null,voice.Voice.Culture.Name);
                        xml.WriteStartElement("prosody",ssml);
                        xml.WriteAttributeString("rate",XmlConvert.ToString(percent)+"%");
                        // Codex replies are arbitrary text, including markup or terminal controls.
                        var spoken=new StringBuilder(text.Length);
                        for(int i=0;i<text.Length;i++) {
                            if(char.IsSurrogatePair(text,i)) { spoken.Append(text,i,2); ++i; }
                            else spoken.Append(XmlConvert.IsXmlChar(text[i]) ? text[i] : ' ');
                        }
                        xml.WriteString(spoken.ToString());
                        xml.WriteEndElement();
                        xml.WriteEndElement();
                    }
                    voice.SpeakSsml(markup.ToString());
                } else voice.Speak(text);
                voice.SetOutputToNull();
                return stream.Length<=2000000 ? stream.ToArray() : new byte[0];
            }
        } catch(InvalidOperationException) {return new byte[0];} catch(System.Runtime.InteropServices.COMException) {return new byte[0];}
    }
}
}
