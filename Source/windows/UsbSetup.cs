using System;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using D = System.Collections.Generic.Dictionary<string,object>;

namespace Passport {
internal static class UsbSetup {
    const string Form = @"<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width, initial-scale=1'><title>Passport 无线网络</title><style>
body{margin:8vh auto;padding:0 1.4em;max-width:26em;color:#142d36;background:#f6f7f3;font:17px/1.6 system-ui,sans-serif}h1{font-size:1.6em}label{display:block;margin-top:1em}input,button{box-sizing:border-box;width:100%;padding:.7em;font:inherit;border:1px solid #668083;border-radius:.4em}button{margin-top:1.4em;background:#174f48;color:white}small{color:#385659}</style>
<h1>配置无线网络</h1><p>将 Passport 保持连接到电脑 USB，输入设备屏幕上的六位配网码。</p><form method='post' action='/pair' autocomplete='off'><label>配网码<input name='pin' inputmode='numeric' pattern='[0-9]{6}' maxlength='6' required></label><label>2.4 GHz 网络名称<input name='ssid' required></label><label>Wi-Fi 密码<input type='password' name='password'></label><small>开放网络请留空。</small><button>通过 USB 写入</button></form></html>";

    static void Respond(HttpListenerContext ctx, int status, string page) {
        byte[] content = Encoding.UTF8.GetBytes(page);
        var response = ctx.Response;
        response.StatusCode = status;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.ContentLength64 = content.Length;
        response.OutputStream.Write(content, 0, content.Length);
    }

    internal static bool Serve(string prefix, string pin, Func<string,string,bool> writeUsb, Action listening) {
        using (var server = new HttpListener()) {
            server.Prefixes.Add(prefix);
            server.Start();
            server.TimeoutManager.EntityBody = TimeSpan.FromSeconds(5);
            server.TimeoutManager.HeaderWait = TimeSpan.FromSeconds(5);
            listening();
            var elapsed = Stopwatch.StartNew();
            TimeSpan lifetime = TimeSpan.FromMinutes(5);
            int attempts = 0;
            while (elapsed.Elapsed < lifetime && attempts < 5) {
                var request = server.GetContextAsync();
                var remaining = lifetime - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero || !request.Wait(remaining)) break;
                var ctx = request.Result;
                bool paired = false;
                try {
                    var req = ctx.Request;
                    if (req.HttpMethod == "GET" && req.RawUrl == "/") Respond(ctx, 200, Form);
                    else if (req.HttpMethod != "POST" || req.RawUrl != "/pair") Respond(ctx, 404, "404");
                    else if (!String.Equals(req.Headers["Origin"], prefix.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) Respond(ctx, 403, "页面来源无效");
                    else if (req.ContentLength64 <= 0 || req.ContentLength64 > 2048 || String.IsNullOrEmpty(req.ContentType) || req.ContentType.Split(';')[0].Trim() != "application/x-www-form-urlencoded") Respond(ctx, 400, "表单格式无效");
                    else {
                        var body = Encoding.UTF8.GetString(Wire.Exactly(req.InputStream, (int)req.ContentLength64));
                        var fields = HttpUtility.ParseQueryString(body, Encoding.UTF8);
                        string ssid = fields["ssid"], password = fields["password"];
                        if (fields["pin"] != pin) { attempts++; Respond(ctx, 403, "配网码错误，请返回重试。"); }
                        else if (String.IsNullOrEmpty(ssid) || Encoding.UTF8.GetByteCount(ssid) > 32 || ssid.IndexOf('\0') >= 0 || password == null || password.IndexOf('\0') >= 0 || Encoding.UTF8.GetByteCount(password) > 63 || (password.Length > 0 && Encoding.UTF8.GetByteCount(password) < 8)) Respond(ctx, 400, "请检查网络名称与密码长度，再返回重试。");
                        else if (elapsed.Elapsed >= lifetime) Respond(ctx, 410, "配网码已过期");
                        else {
                            paired = writeUsb(ssid, password);
                            Respond(ctx, paired ? 200 : 503, paired ? "设备已确认写入。请在设备上查看无线网络连接状态。" : "设备未确认写入。请检查 USB 连接后重试。");
                        }
                    }
                } catch (IOException) { }
                catch (HttpListenerException) { }
                finally { ctx.Response.AbortSafeClose(); }
                if (paired) return true;
            }
            return false;
        }
    }

    static void AbortSafeClose(this HttpListenerResponse response) {
        try { response.Close(); } catch (HttpListenerException) { }
    }

    internal static bool Exchange(Action<string> send, Func<string> read, string command, string expected) {
        send(command);
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(8)) {
            string line;
            try { line = read(); } catch (TimeoutException) { continue; }
            if (line == null || line.TrimEnd('\r') == "DOT-INVALID") return false;
            if (line.TrimEnd('\r') == expected) return true;
        }
        return false;
    }

    public static int Run(string port, IPAddress ip) {
        string address = ip.ToString();
        string prefix = "https://" + address + ":48322/";
        var cfg = Wire.Settings();
        byte[] bytes = new byte[4];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        string pin = (BitConverter.ToUInt32(bytes, 0) % 1000000).ToString("D6");
        using (var usb = new SerialPort(port, 115200)) {
            usb.Encoding = new UTF8Encoding(false);
            usb.DtrEnable = usb.RtsEnable = false;
            usb.ReadTimeout = 500; usb.WriteTimeout = 3000;
            usb.Open(); usb.DiscardInBuffer(); usb.WriteLine("");
            try {
                bool paired = Serve(prefix, pin, (ssid, password) => {
                    var data = Wire.Obj("ssid", ssid, "password", password, "host", address, "key", cfg["key"], "cert", cfg["cert"]);
                    return Exchange(usb.WriteLine, usb.ReadLine, "DOT1 " + Wire.Json(data), "DOT-PAIRED");
                }, () => {
                    if (!Exchange(usb.WriteLine, usb.ReadLine, "DOT-WEB " + address + " " + pin, "DOT-WEB-OK"))
                        throw new IOException("USB device did not confirm the setup screen. Check firmware and port.");
                    Console.WriteLine(prefix);
                });
                return paired ? 0 : 1;
            } finally { try { usb.WriteLine("DOT-WEB-END"); } catch (IOException) { } }
        }
    }
}
}
