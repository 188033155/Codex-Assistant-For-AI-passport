using System;
using System.IO;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
// 16 kHz, PCM16 little-endian. Only scalar measurements leave the recording worker.
internal sealed class RecordingLevel {
    public int DurationMs, Peak, SpeechLevel, Accepted, Rejected, BelowConfidence;
    public double Gain=1, Confidence;
    public string Outcome="receiving", Provider="windows";

    public void Prepare(MemoryStream pcm) {
        int count=checked((int)pcm.Length/2);
        DurationMs=count/16;
        if(count==0) return;
        byte[] bytes=pcm.GetBuffer();
        double[] levels=new double[(count+319)/320];
        long sum=0;
        for(int i=0;i<count;i++) sum+=BitConverter.ToInt16(bytes,2*i);
        int bias=(int)(sum/count);
        for(int frame=0;frame<levels.Length;frame++) {
            int start=frame*320, end=Math.Min(count,start+320);
            double energy=0;
            for(int i=start;i<end;i++) {
                int v=BitConverter.ToInt16(bytes,2*i)-bias;
                Peak=Math.Max(Peak,Math.Abs(v)); energy+=(double)v*v;
            }
            levels[frame]=Math.Sqrt(energy/(end-start));
        }
        Array.Sort(levels);
        // Use the loudest typical 20 ms frames, so pauses and a single click do not set gain.
        SpeechLevel=(int)Math.Round(levels[(levels.Length-1)*95/100]);
        if(SpeechLevel<4) return;
        Gain=Math.Max(1,Math.Min(24,3000.0/SpeechLevel));
        if(Gain<1.1 && Math.Abs(bias)<16) {Gain=1;return;}
        for(int i=0;i<count;i++) {
            double v=(BitConverter.ToInt16(bytes,2*i)-bias)*Gain;
            int sample=(int)Math.Round(Math.Max(short.MinValue,Math.Min(short.MaxValue,v)));
            bytes[2*i]=(byte)(sample&255);bytes[2*i+1]=(byte)((sample>>8)&255);
        }
    }

    public D Report() {return Wire.Obj("utc",DateTime.UtcNow.ToString("o"),"durationMs",DurationMs,
        "peak",Peak,"frameRms95",SpeechLevel,"gain",Math.Round(Gain,2),"accepted",Accepted,
        "rejected",Rejected,"belowConfidence",BelowConfidence,"confidence",Math.Round(Confidence,2),"outcome",Outcome,"provider",Provider);}
}
}
