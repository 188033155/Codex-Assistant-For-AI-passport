using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Text;
using System.Threading;

namespace Passport {
internal static class Voice {
    const int BytesPerSecond = 32000;
    static volatile System.Collections.Generic.Dictionary<string,object> last=Wire.Obj("outcome","waiting");
    public static System.Collections.Generic.Dictionary<string,object> LastCapture {get {return last;}}

    internal static string Transcribe(Stream pcm) {
        return Recognize(pcm,new RecordingLevel());
    }
    static string Recognize(Stream pcm,RecordingLevel level) {
        var engine = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(
            item => item.Culture.Name.Equals("zh-CN", StringComparison.OrdinalIgnoreCase));
        if (engine == null) throw new InvalidOperationException("电脑缺少简体中文语音识别");
        using (var recognizer = new SpeechRecognitionEngine(engine)) {
            recognizer.LoadGrammar(new DictationGrammar());
            recognizer.SetInputToAudioStream(pcm, new SpeechAudioFormatInfo(16000,
                AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            var transcript = new StringBuilder();
            using (var ended = new ManualResetEvent(false)) {
                Exception failure = null;
                recognizer.SpeechRecognized += (sender, evt) => {
                    level.Confidence=Math.Max(level.Confidence,evt.Result.Confidence);
                    AddCandidate(transcript,level,evt.Result.Text,evt.Result.Confidence);
                };
                recognizer.SpeechRecognitionRejected += (sender,evt) => {level.Rejected++;};
                recognizer.RecognizeCompleted += (sender, evt) => { failure=evt.Error; ended.Set(); };
                recognizer.RecognizeAsync(RecognizeMode.Multiple);
                if (!ended.WaitOne(TimeSpan.FromSeconds(45))) {
                    recognizer.RecognizeAsyncCancel();
                    ended.WaitOne();
                    throw new TimeoutException();
                }
                if (failure!=null) throw new InvalidOperationException("Recognition failed",failure);
            }
            return transcript.ToString().Trim();
        }
    }

    internal static void AddCandidate(StringBuilder transcript,RecordingLevel level,string text,float confidence) {
        if (String.IsNullOrWhiteSpace(text)) return;
        if (confidence<0.25f) level.BelowConfidence++;
        level.Accepted++;
        transcript.Append(text);
    }

    public static void Receive(Stream link, Inbox inbox, string id) {
        if (!inbox.BeginRecord(id)) {Wire.Write(link, Wire.Obj("ready",false));return;}
        try {
            Wire.Write(link,Wire.Obj("ready",true));
            ReceiveSamples(link,inbox,id);
        } finally {inbox.EndRecord(id);}
    }
    static void ReceiveSamples(Stream link, Inbox inbox, string id) {
        using (var pcm = new MemoryStream()) {
            for (;;) {
                int count = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(Wire.Exactly(link, 4), 0));
                if (count == -1) { Wire.Write(link, Wire.Obj("error", "录音已取消")); return; }
                if (count == 0) break;
                if (count < 0 || count > 4096 || count % 2 != 0 || pcm.Length + count > 30 * BytesPerSecond)
                    throw new InvalidDataException("Invalid PCM length");
                var frame = Wire.Exactly(link, count);
                pcm.Write(frame, 0, count);
            }
            var level=new RecordingLevel();
            level.Prepare(pcm);
            if (pcm.Length < BytesPerSecond / 4 || level.SpeechLevel<4) {
                bool shortClip=pcm.Length<BytesPerSecond/4;
                level.Outcome=shortClip ? "too_short" : "near_silence";
                last=level.Report();
                Wire.Write(link,Wire.Obj("error",shortClip ? "录音太短，请重录" : "麦克风输入太轻，请靠近说话")); return;
            }
            string error = null;
            try {
                level.Provider=Doubao.Enabled ? "doubao" : "windows";
                string text;
                if (level.Provider=="doubao") text=Doubao.Transcribe(pcm.ToArray());
                else {
                    // SAPI needs a trailing pause when the button is released immediately after speaking.
                    pcm.Write(new byte[BytesPerSecond],0,BytesPerSecond);pcm.Position=0;
                    text=Recognize(pcm,level);
                }
                if (text.Length == 0) {level.Outcome="no_match"; error="收到声音，未听清中文，请重录";}
                else if (!inbox.DraftReply(id, text,level.BelowConfidence>0)) {level.Outcome="expired";error = "此回复已过期";}
                else level.Outcome="draft";
            } catch (Exception e) {
                level.Outcome="engine_error_"+e.GetType().Name;
                error=level.Provider=="doubao" ? "豆包识别失败，请检查密钥、服务权限和网络" : "中文识别不可用，请检查电脑语音包";
            }
            last=level.Report();
            Wire.Write(link, error == null ? Wire.Obj("ok", true) : Wire.Obj("error", error));
        }
    }
}
}
