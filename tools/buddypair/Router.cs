using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Match the two fixed HTTP requests emitted by vibebuddy-hook. Never forward an
// arbitrary URL, client headers, or a second request on a keep-alive socket.
sealed class Router : IDisposable
{
    readonly TcpListener listener;
    readonly Box claude, codex;
    readonly SemaphoreSlim slots = new SemaphoreSlim(16);
    volatile bool stopped;

    public Router(int port, Box a, Box b)
    {
        claude = a;
        codex = b;
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.ExclusiveAddressUse = true;
        listener.Start(32);
        new Thread(Accept) { IsBackground = true }.Start();
    }

    public void Dispose() { stopped = true; listener.Stop(); }

    void Accept()
    {
        while (!stopped)
        {
            try {
                var client = listener.AcceptTcpClient();
                if (!slots.Wait(0)) { client.Close(); continue; }
                ThreadPool.QueueUserWorkItem(Handle, client);
            }
            catch (SocketException) { if (!stopped) Thread.Sleep(100); }
            catch (ObjectDisposedException) { return; }
        }
    }

    void Handle(object state)
    {
        try {
            using (var client = (TcpClient)state) {
                client.ReceiveTimeout = client.SendTimeout = 1500;
                using (var stream = client.GetStream()) {
                    try { Serve(stream); }
                    catch (InvalidDataException) { Reply(stream, 400, "{}"); }
                    catch (WebException) { Reply(stream, 503, "{}"); }
                }
            }
        }
        catch (IOException) { } // The stock hook gives up after 500 ms.
        catch (SocketException) { }
        catch (Exception ex) { Program.Log("Request failed: " + ex.GetType().Name); }
        finally { slots.Release(); }
    }

    void Serve(NetworkStream stream)
    {
        var buf = new byte[8192];
        int used = 0, end = -1;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (end < 0) {
            if (used == buf.Length || clock.ElapsedMilliseconds > 2000) throw new InvalidDataException();
            int n = stream.Read(buf, used, buf.Length - used);
            if (n == 0) return;
            int start = Math.Max(0, used - 3);
            used += n;
            for (int i = start; i <= used - 4; i++)
                if (buf[i] == 13 && buf[i+1] == 10 && buf[i+2] == 13 && buf[i+3] == 10) { end = i+4; break; }
        }
        var lines = Encoding.ASCII.GetString(buf, 0, end-4).Split(new[]{"\r\n"}, StringSplitOptions.None);
        int length = -1;
        bool json = false;
        for (int i = 1; i < lines.Length; i++) {
            int k = lines[i].IndexOf(':');
            if (k < 1) throw new InvalidDataException();
            string key = lines[i].Substring(0, k).Trim().ToLowerInvariant();
            string value = lines[i].Substring(k+1).Trim();
            if (key == "content-length" && (length != -1 || !int.TryParse(value, out length) || length < 0 || length > 65536))
                throw new InvalidDataException();
            if (key == "content-type") json = value.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase);
            if (key == "transfer-encoding" || key == "origin") throw new InvalidDataException();
        }
        Box target;
        switch (lines[0]) {
            case "GET /v1/status HTTP/1.1":
                Reply(stream, 200, new JavaScriptSerializer().Serialize(new { claude = claude.Status, codex = codex.Status }));
                return;
            case "POST /v1/claude-hooks HTTP/1.1": target = claude; break;
            case "POST /v1/codex-hooks HTTP/1.1": target = codex; break;
            default: Reply(stream, 404, "{}"); return;
        }
        if (!json || length < 1 || used-end > length) throw new InvalidDataException();
        var body = new byte[length];
        int pos = used-end;
        Array.Copy(buf, end, body, 0, pos);
        while (pos < length) {
            if (clock.ElapsedMilliseconds > 2000) throw new InvalidDataException();
            int n = stream.Read(body, pos, length-pos);
            if (n == 0) return;
            pos += n;
        }
        int code = target.Forward(body);
        Reply(stream, code, code == 202 ? "{\"accepted\":true}" : "{\"accepted\":false}");
    }

    static void Reply(NetworkStream stream, int code, string data)
    {
        byte[] body = Encoding.UTF8.GetBytes(data);
        byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " " + ((HttpStatusCode)code).ToString() +
            "\r\nContent-Type: application/json\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
        stream.Write(header, 0, header.Length);
        stream.Write(body, 0, body.Length);
    }
}
