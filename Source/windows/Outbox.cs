using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal sealed class Outbox {
    readonly string root = Path.Combine(Wire.Home, "outbox");

    public void Save(Card card) {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, card.Id + ".ready");
        if (File.Exists(path) || File.Exists(Path.ChangeExtension(path,"sending")) || File.Exists(Path.ChangeExtension(path,"queued"))) return;
        string review = Path.ChangeExtension(path,"review");
        if (File.Exists(review)) { File.Move(review,path); return; }
        var data = Wire.Obj("id",card.Id,"thread",card.Thread,"folder",card.Folder,
            "profile",card.Profile,"text",card.Transcript,"source",card.Source);
        File.WriteAllText(path + ".tmp", Wire.Json(data), new UTF8Encoding(false));
        File.Move(path + ".tmp", path);
    }

    public void Reviewed(string id) { File.Delete(Path.Combine(root, id + ".review")); }

    public D Take(string profile, List<Card> cards) {
        if (!Directory.Exists(root)) return Wire.Obj();
        foreach (string path in Directory.GetFiles(root, "*.sending")) {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromMinutes(2))
                File.Move(path, Path.ChangeExtension(path, "review"));
        }
        foreach (string path in Directory.GetFiles(root, "*.review")) {
            string id = Path.GetFileNameWithoutExtension(path);
            if (cards.Any(c => c.Id == id) || cards.Count >= 64) continue;
            var data = Wire.Parse(File.ReadAllText(path));
            cards.Insert(0, new Card { Id=id, Kind="failed", Source="请核对原会话 / " + Wire.Clip(Wire.S(data,"source"),48),
                Thread=Wire.S(data,"thread"), Folder=Wire.S(data,"folder"), Profile=Wire.S(data,"profile"), Text="请先检查电脑上的原会话。",
                Transcript=Wire.S(data,"text"), Options=new[]{"再次发送","重新录音"}, Until=DateTime.UtcNow.AddHours(2) });
        }
        foreach (string path in Directory.GetFiles(root, "*.ready").OrderBy(File.GetCreationTimeUtc)) {
            var data = Wire.Parse(File.ReadAllText(path));
            if (!String.Equals(profile, Wire.S(data,"profile"), StringComparison.OrdinalIgnoreCase)) continue;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            File.Move(path, Path.ChangeExtension(path, "sending"));
            return data;
        }
        foreach (string path in Directory.GetFiles(root,"*.queued").OrderBy(File.GetLastWriteTimeUtc)) {
            if (DateTime.UtcNow-File.GetLastWriteTimeUtc(path)<TimeSpan.FromSeconds(10)) continue;
            var data=Wire.Parse(File.ReadAllText(path));
            if (!String.Equals(profile,Wire.S(data,"profile"),StringComparison.OrdinalIgnoreCase)) continue;
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow);
            data["inspect"]=true;
            return data;
        }
        return Wire.Obj();
    }

    public D Review(string profile,string thread) {
        if (!Directory.Exists(root)) return Wire.Obj();
        var matches=Directory.GetFiles(root,"*.review").Select(p=>Wire.Parse(File.ReadAllText(p)))
            .Where(d=>String.Equals(Wire.S(d,"profile"),profile,StringComparison.OrdinalIgnoreCase) && Wire.S(d,"thread")==thread).Take(2).ToArray();
        return matches.Length==1 ? matches[0] : Wire.Obj();
    }

    public bool Retry(string profile,string thread,string id) {
        var item=Review(profile,thread);
        if (!item.ContainsKey("id") || Wire.S(item,"id")!=id) return false;
        string path=Path.Combine(root,id+".review");
        File.Move(path,Path.ChangeExtension(path,"ready"));
        return true;
    }

    public void Finish(string id, string state,bool inspect) {
        Guid value;
        if (!Guid.TryParseExact(id, "N", out value)) return;
        string path = Path.Combine(root, id + (inspect ? ".queued" : ".sending"));
        if (!File.Exists(path)) return;
        if (state=="received") File.Delete(path);
        else if (!inspect) File.Move(path,Path.ChangeExtension(path,state=="queued" ? "queued" : "review"));
        else if (state=="missing" && DateTime.UtcNow-File.GetCreationTimeUtc(path)>TimeSpan.FromMinutes(2))
            File.Move(path,Path.ChangeExtension(path,"review"));
    }
}
}
