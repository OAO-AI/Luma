using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Luma
{
    /// <summary>
    /// Minimal loopback-only HTTP/1.1 server (TcpListener on 127.0.0.1) serving
    /// the embedded UI and a token-protected JSON API. Avoids http.sys URL ACLs
    /// so Luma remains portable without administrator rights.
    /// </summary>
    public class HttpServer
    {
        private const string Csp =
            "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; " +
            "script-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

        private readonly AppCore app;
        private readonly string token;
        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool running;
        // JavaScriptSerializer is not documented as thread-safe; one instance per worker thread.
        [ThreadStatic] private static JavaScriptSerializer tlsJson;
        private static JavaScriptSerializer Json
        {
            get { return tlsJson ?? (tlsJson = new JavaScriptSerializer()); }
        }
        // Static UI assets are immutable; encode once instead of on every request.
        private static byte[] stylesBytes;
        private static byte[] appJsBytes;
        private byte[] indexBytes;

        public int Port { get; private set; }
        public string Token { get { return token; } }

        // Wired by Program after both server and UI host exist.
        public Action ShowRequested;
        public Action QuitRequested;

        public HttpServer(AppCore app)
        {
            this.app = app;
            this.token = GenerateToken();
        }

        public static string GenerateToken()
        {
            byte[] b = new byte[24];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(b);
            }
            StringBuilder sb = new StringBuilder(48);
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }

        public void Start(int preferredPort)
        {
            for (int p = preferredPort; p <= preferredPort + 20; p++)
            {
                TcpListener l = null;
                try
                {
                    l = new TcpListener(IPAddress.Loopback, p);
                    l.Start(64);
                    listener = l;
                    Port = p;
                    break;
                }
                catch (SocketException)
                {
                    try { if (l != null) l.Stop(); } catch { }
                }
            }
            if (listener == null)
            {
                throw new InvalidOperationException("没有可用的本地端口（" + preferredPort + "–" + (preferredPort + 20) + "）");
            }
            app.Port = Port;
            running = true;
            acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Name = "LumaHttp";
            acceptThread.Start();
        }

        public void Stop()
        {
            running = false;
            try { if (listener != null) listener.Stop(); } catch { }
            listener = null;
        }

        private void AcceptLoop()
        {
            while (running)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch
                {
                    if (!running) break;
                    continue;
                }
                TcpClient c = client;
                ThreadPool.QueueUserWorkItem(delegate(object st) { HandleClient(c); });
            }
        }

        // ==================================================================
        // Per-connection handling
        // ==================================================================
        private void HandleClient(TcpClient client)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 6000;
                client.SendTimeout = 6000;
                using (NetworkStream ns = client.GetStream())
                {
                    string method, path, parseError;
                    Dictionary<string, string> headers;
                    byte[] body;
                    if (!ReadRequest(ns, out method, out path, out headers, out body, out parseError))
                    {
                        if (parseError != null) SendText(ns, 400, "Bad Request", "text/plain; charset=utf-8", parseError);
                        return;
                    }
                    Dispatch(ns, method, path, headers, body);
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch { }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private static int FindHeaderEnd(byte[] buf, int len)
        {
            for (int i = 0; i + 3 < len; i++)
            {
                if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10) return i;
            }
            return -1;
        }

        private static bool ReadRequest(NetworkStream ns, out string method, out string path,
            out Dictionary<string, string> headers, out byte[] body, out string parseError)
        {
            method = null; path = null; body = new byte[0]; parseError = null;
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            MemoryStream ms = new MemoryStream();
            byte[] buf = new byte[8192];
            int headerEnd = -1;
            int total = 0;
            while (headerEnd < 0)
            {
                int n = ns.Read(buf, 0, buf.Length);
                if (n <= 0)
                {
                    if (total == 0) return false;
                    parseError = "incomplete request";
                    return false;
                }
                ms.Write(buf, 0, n);
                total += n;
                if (total > 131072) { parseError = "request too large"; return false; }
                headerEnd = FindHeaderEnd(ms.GetBuffer(), total);
            }
            byte[] all = ms.GetBuffer();
            string head = Encoding.ASCII.GetString(all, 0, headerEnd);
            string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            string[] rl = lines[0].Split(' ');
            if (rl.Length < 2) { parseError = "bad request line"; return false; }
            method = rl[0].Trim().ToUpperInvariant();
            path = rl[1];
            int q = path.IndexOf('?');
            if (q >= 0) path = path.Substring(0, q);

            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c <= 0) continue;
                string k = lines[i].Substring(0, c).Trim();
                string v = lines[i].Substring(c + 1).Trim();
                headers[k] = v;
            }

            int contentLength = 0;
            string cl;
            if (headers.TryGetValue("content-length", out cl))
            {
                int.TryParse(cl, out contentLength);
            }
            if (contentLength < 0) contentLength = 0;
            if (contentLength > 131072) { parseError = "body too large"; return false; }

            string expect;
            if (contentLength > 0 && headers.TryGetValue("expect", out expect) &&
                expect.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                ns.Write(cont, 0, cont.Length);
                ns.Flush();
            }

            body = new byte[contentLength];
            int dataStart = headerEnd + 4;
            int avail = total - dataStart;
            int copied = Math.Min(avail, contentLength);
            if (copied > 0) Buffer.BlockCopy(all, dataStart, body, 0, copied);
            int got = copied;
            while (got < contentLength)
            {
                int n = ns.Read(body, got, contentLength - got);
                if (n <= 0) break;
                got += n;
            }
            if (got < contentLength) { parseError = "incomplete body"; return false; }
            return true;
        }

        // ==================================================================
        // Responses
        // ==================================================================
        private static void SendRaw(NetworkStream ns, int code, string reason, string contentType,
            byte[] body, string extraHeaders)
        {
            StringBuilder sb = new StringBuilder(512);
            sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(reason).Append("\r\n");
            if (contentType != null) sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(body != null ? body.Length : 0).Append("\r\n");
            sb.Append("Connection: close\r\n");
            sb.Append("Cache-Control: no-store\r\n");
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            sb.Append("Referrer-Policy: no-referrer\r\n");
            sb.Append("X-Frame-Options: DENY\r\n");
            if (extraHeaders != null) sb.Append(extraHeaders);
            sb.Append("\r\n");
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            ns.Write(head, 0, head.Length);
            if (body != null && body.Length > 0) ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        private static void SendText(NetworkStream ns, int code, string reason, string contentType, string text)
        {
            SendRaw(ns, code, reason, contentType, Encoding.UTF8.GetBytes(text ?? ""), null);
        }

        private void SendJson(NetworkStream ns, int code, object payload)
        {
            string s;
            try { s = Json.Serialize(payload); }
            catch { s = "{\"ok\":false,\"error\":\"序列化失败\"}"; }
            SendRaw(ns, code, code == 200 ? "OK" : "Bad Request", "application/json; charset=utf-8",
                Encoding.UTF8.GetBytes(s), null);
        }

        private void SendError(NetworkStream ns, int code, string message)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ok"] = false;
            d["error"] = message;
            SendRaw(ns, code, code == 401 ? "Unauthorized" : code == 403 ? "Forbidden" : code == 404 ? "Not Found" : "Bad Request",
                "application/json; charset=utf-8", Encoding.UTF8.GetBytes(Json.Serialize(d)), null);
        }

        // ==================================================================
        // Routing
        // ==================================================================
        private bool HostOk(Dictionary<string, string> headers)
        {
            string host;
            if (!headers.TryGetValue("host", out host)) return false;
            return string.Equals(host, "127.0.0.1:" + Port, StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "localhost:" + Port, StringComparison.OrdinalIgnoreCase);
        }

        private bool OriginOk(Dictionary<string, string> headers)
        {
            string origin;
            if (!headers.TryGetValue("origin", out origin) || string.IsNullOrEmpty(origin)) return true;
            return string.Equals(origin, "http://127.0.0.1:" + Port, StringComparison.OrdinalIgnoreCase)
                || string.Equals(origin, "http://localhost:" + Port, StringComparison.OrdinalIgnoreCase);
        }

        private bool TokenOk(Dictionary<string, string> headers)
        {
            string got;
            if (!headers.TryGetValue("x-luma-token", out got) || got == null) return false;
            byte[] a = Encoding.UTF8.GetBytes(got);
            byte[] b = Encoding.UTF8.GetBytes(token);
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private void Dispatch(NetworkStream ns, string method, string path, Dictionary<string, string> headers, byte[] body)
        {
            if (!HostOk(headers))
            {
                SendError(ns, 403, "非法的 Host");
                return;
            }

            // ---- static UI ----
            if (method == "GET")
            {
                if (path == "/" || path == "/index.html")
                {
                    byte[] html = indexBytes ?? (indexBytes = Encoding.UTF8.GetBytes(WebUi.IndexHtml(token)));
                    SendRaw(ns, 200, "OK", "text/html; charset=utf-8", html,
                        "Content-Security-Policy: " + Csp + "\r\n");
                    return;
                }
                if (path == "/styles.css")
                {
                    byte[] css = stylesBytes ?? (stylesBytes = Encoding.UTF8.GetBytes(WebUi.StylesCss()));
                    SendRaw(ns, 200, "OK", "text/css; charset=utf-8", css, null);
                    return;
                }
                if (path == "/app.js")
                {
                    byte[] js = appJsBytes ?? (appJsBytes = Encoding.UTF8.GetBytes(WebUi.AppJs()));
                    SendRaw(ns, 200, "OK", "application/javascript; charset=utf-8", js, null);
                    return;
                }
                if (path == "/favicon.ico")
                {
                    byte[] ico = WebUi.IcoBytes();
                    if (ico == null) { SendError(ns, 404, "图标缺失"); return; }
                    SendRaw(ns, 200, "OK", "image/x-icon", ico, null);
                    return;
                }
                if (path == "/api/health")
                {
                    Dictionary<string, object> h = new Dictionary<string, object>();
                    h["app"] = "luma";
                    h["version"] = AppCore.Version;
                    SendJson(ns, 200, h);
                    return;
                }
            }

            if (path.StartsWith("/api/", StringComparison.Ordinal))
            {
                if (!OriginOk(headers) || !TokenOk(headers))
                {
                    SendError(ns, 401, "未授权的请求");
                    return;
                }
                DispatchApi(ns, method, path, body);
                return;
            }

            SendError(ns, 404, "未找到资源");
        }

        private Dictionary<string, object> ParseBody(byte[] body)
        {
            try
            {
                if (body == null || body.Length == 0) return new Dictionary<string, object>();
                string s = Encoding.UTF8.GetString(body);
                object o = Json.DeserializeObject(s);
                return o as Dictionary<string, object>;
            }
            catch { return null; }
        }

        private static int IntField(Dictionary<string, object> d, string key, int def)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            try { return Convert.ToInt32(v); } catch { return def; }
        }

        private static string StrField(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            return Convert.ToString(v);
        }

        private static bool BoolField(Dictionary<string, object> d, string key, bool def)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            string s = Convert.ToString(v);
            if (string.IsNullOrEmpty(s)) return def;
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }

        private Dictionary<string, object> OkState()
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["ok"] = true;
            r["state"] = app.Snapshot();
            return r;
        }

        private void DispatchApi(NetworkStream ns, string method, string path, byte[] body)
        {
            if (method == "GET" && path == "/api/state")
            {
                SendJson(ns, 200, app.Snapshot());
                return;
            }

            if (method == "POST")
            {
                if (path == "/api/set")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    int index = IntField(d, "index", 0);
                    string field = StrField(d, "field");
                    int value = IntField(d, "value", 0);
                    string err;
                    if (!app.SetDisplay(index, field ?? "", value, out err))
                    {
                        SendError(ns, 400, err ?? "设置失败");
                        return;
                    }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/mode")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    int index = IntField(d, "index", 0);
                    int width = IntField(d, "width", 0);
                    int height = IntField(d, "height", 0);
                    int refreshRate = IntField(d, "refreshRate", 0);
                    string err;
                    if (!app.SetDisplayMode(index, width, height, refreshRate, out err))
                    {
                        SendError(ns, 400, err ?? "切换显示模式失败");
                        return;
                    }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/preset")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    int index = IntField(d, "index", 0);
                    int value = IntField(d, "value", 100);
                    if (index == 0)
                    {
                        app.SetAllBrightness(value);
                    }
                    else
                    {
                        string err;
                        if (!app.SetDisplay(index, "brightness", value, out err))
                        {
                            SendError(ns, 400, err ?? "设置失败");
                            return;
                        }
                    }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/reset")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    int index = IntField(d, "index", 0);
                    if (index == 0) app.ResetAll();
                    else if (!app.ResetDisplay(index)) { SendError(ns, 400, "找不到该显示器"); return; }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/refresh")
                {
                    app.ReloadMonitors();
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/templates/save")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    string err;
                    if (!app.SaveTemplate(StrField(d, "name"), out err))
                    {
                        SendError(ns, 400, err ?? "保存模板失败");
                        return;
                    }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/templates/apply")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    string err;
                    if (!app.ApplyTemplate(StrField(d, "id") ?? "", out err))
                    {
                        SendError(ns, 400, err ?? "应用模板失败");
                        return;
                    }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/templates/rename")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    string err;
                    if (!app.RenameTemplate(StrField(d, "id") ?? "", StrField(d, "name"), out err))
                    {
                        SendError(ns, 400, err ?? "重命名失败");
                        return;
                    }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/templates/delete")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    string err;
                    if (!app.DeleteTemplate(StrField(d, "id") ?? "", out err))
                    {
                        SendError(ns, 400, err ?? "删除模板失败");
                        return;
                    }
                    try { app.RunScheduleCheck(); } catch { }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/templates/schedule")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    bool enabled = BoolField(d, "enabled", false);
                    string err;
                    if (!app.SetTemplateSchedule(StrField(d, "id") ?? "", enabled, StrField(d, "start"), StrField(d, "end"), out err))
                    {
                        SendError(ns, 400, err ?? "保存定时设置失败");
                        return;
                    }
                    try { app.RunScheduleCheck(); } catch { }
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/autostart")
                {
                    Dictionary<string, object> d = ParseBody(body);
                    if (d == null) { SendError(ns, 400, "请求格式无效"); return; }
                    bool enabled = BoolField(d, "enabled", false);
                    string err;
                    if (!AutoStart.SetEnabled(enabled, out err))
                    {
                        SendError(ns, 400, err ?? "设置开机自启失败");
                        return;
                    }
                    app.InvalidateAutoStartCache();
                    SendJson(ns, 200, OkState());
                    return;
                }
                if (path == "/api/window/show")
                {
                    Action show = ShowRequested;
                    if (show != null) { try { show(); } catch { } }
                    Dictionary<string, object> r = new Dictionary<string, object>();
                    r["ok"] = true;
                    SendJson(ns, 200, r);
                    return;
                }
                if (path == "/api/quit")
                {
                    Dictionary<string, object> r = new Dictionary<string, object>();
                    r["ok"] = true;
                    SendJson(ns, 200, r);
                    ThreadPool.QueueUserWorkItem(delegate(object st)
                    {
                        Thread.Sleep(180);
                        Action quit = QuitRequested;
                        if (quit != null) { try { quit(); } catch { } }
                    });
                    return;
                }
            }
            SendError(ns, 404, "未知接口");
        }
    }
}