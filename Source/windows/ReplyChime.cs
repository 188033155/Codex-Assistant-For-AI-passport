using System;

namespace Passport {
internal static class ReplyChime {
    // Same PCM format as narration: 16 kHz, signed 16-bit little endian, mono.
    public static readonly byte[] Pcm=Generate();

    static byte[] Generate() {
        const int rate=16000, ringSamples=2880, pauseSamples=480;
        var pcm=new byte[(ringSamples+pauseSamples)*2];
        for(int i=0;i<ringSamples;i++) {
            double t=(double)i/rate;
            double bell=Math.Sin(2*Math.PI*1174.66*t)+0.34*Math.Exp(-35*t)*Math.Sin(2*Math.PI*2349.32*t);
            double ramp=Math.Min(1.0,Math.Min(i/64.0,(ringSamples-1-i)/160.0));
            short sample=(short)Math.Round(10500*bell*ramp*Math.Exp(-20*t));
            pcm[2*i]=(byte)(sample & 255);
            pcm[2*i+1]=(byte)((sample>>8) & 255);
        }
        return pcm;
    }
}
}
