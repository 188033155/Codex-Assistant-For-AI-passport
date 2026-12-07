using System;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Threading;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal static class Wire {
    public const string PipeName = "FoloPassportCodex1";
    public static readonly string Home = Environment.GetEnvironmentVariable("PASSPORT_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CodexPassport");
    public static string Pipe { get { return Environment.GetEnvironmentVariable("PASSPORT_PIPE") ?? PipeName; } }
    public static int Port { get { return int.Parse(Environment.GetEnvironmentVariable("PASSPORT_PORT") ?? "48321"); } }
    public static D Obj(params object[] pairs) {
        var d = new D();
        for (int i=0;i<pairs.Length;i+=2) d.Add((string)pairs[i],pairs[i+1]);
        return d;
    }
    public static object Get(D d,string k) { object v; return d!=null && d.TryGetValue(k,out v) ? v : null; }
    public static string S(D d,string k) { return Get(d,k) as string ?? ""; }
    public static D Parse(string s) { return new JavaScriptSerializer{MaxJsonLength=2097152}.Deserialize<D>(s); }
    public static string Json(object obj) { return new JavaScriptSerializer().Serialize(obj); }
    public static string Clip(string s,int budget) {
        if (Encoding.UTF8.GetByteCount(s)<=budget) return s;
        var el=System.Globalization.StringInfo.GetTextElementEnumerator(s);
        var sb=new StringBuilder(); int bytes=3;
        while(el.MoveNext()) { string x=el.GetTextElement(); bytes+=Encoding.UTF8.GetByteCount(x); if(bytes>budget) break; sb.Append(x); }
        return sb.Append("…").ToString();
    }
    public static byte[] Exactly(Stream s,int n) {
        byte[] b=new byte[n]; int pos=0;
        while(pos<n) { int count=s.Read(b,pos,n-pos); if(count==0) throw new EndOfStreamException(); pos+=count; }
        return b;
    }
    public static D Read(Stream s,int limit) {
        int len=IPAddress.NetworkToHostOrder(BitConverter.ToInt32(Exactly(s,4),0));
        if(len<=0 || len>limit) throw new InvalidDataException("frame length");
        return Parse(new UTF8Encoding(false,true).GetString(Exactly(s,len)));
    }
    public static void Write(Stream s,object o) {
        byte[] data=Encoding.UTF8.GetBytes(Json(o));
        byte[] h=BitConverter.GetBytes(IPAddress.HostToNetworkOrder(data.Length));
        s.Write(h,0,4); s.Write(data,0,data.Length); s.Flush();
    }
    public static D Call(D req,CancellationToken cancel) {
        using(var pipe=new NamedPipeClientStream(".",Pipe,PipeAccessRights.ReadWrite,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification,HandleInheritability.None)) {
            pipe.Connect(1800);
            using(cancel.Register(pipe.Dispose)) { Write(pipe,req); return Read(pipe,65536); }
        }
    }
    public static string RandomKey() {
        byte[] key=new byte[32]; using(var rng=RandomNumberGenerator.Create()) rng.GetBytes(key);
        return BitConverter.ToString(key).Replace("-","").ToLowerInvariant();
    }
    public static void Init(string sid) {
        Directory.CreateDirectory(Home);
        string file=Path.Combine(Home,"pair.json");
        if(File.Exists(file)) return;
        using(var rsa=RSA.Create(2048)) {
            var req=new CertificateRequest("CN=passport.local",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment|X509KeyUsageFlags.KeyCertSign,true));
            var san=new SubjectAlternativeNameBuilder(); san.AddDnsName("passport.local"); req.CertificateExtensions.Add(san.Build());
            using(var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10))) {
                string pem="-----BEGIN CERTIFICATE-----\n"+Convert.ToBase64String(cert.RawData,Base64FormattingOptions.InsertLineBreaks)+"\n-----END CERTIFICATE-----\n";
                string pass=RandomKey();
                string tmp=Path.Combine(Home,Guid.NewGuid().ToString("N")+".tmp");
                try {
                    File.WriteAllText(tmp,Json(Obj("sid",sid,"key",RandomKey(),"cert",pem,"pfx",Convert.ToBase64String(cert.Export(X509ContentType.Pfx,pass)),"password",pass)),new UTF8Encoding(false));
                    File.Move(tmp,file);
                } finally { if(File.Exists(tmp)) File.Delete(tmp); }
            }
        }
    }
    public static D Settings() { return Parse(File.ReadAllText(Path.Combine(Home,"pair.json"))); }
}
}
