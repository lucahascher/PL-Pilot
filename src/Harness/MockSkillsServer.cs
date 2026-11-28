using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace PlsqlDevAgent.Harness
{
    /// <summary>
    /// A tiny static web server for skills (raw TCP, no URL ACL needed): serves <see cref="Files"/> by their (escaped) path,
    /// answers 401 for <see cref="Unauthorized"/>, 404 for anything else and 503 while <see cref="Down"/> is set.
    /// </summary>
    internal sealed class MockSkillsServer
    {
        private readonly TcpListener _listener;
        public int Port { get; }
        public readonly ConcurrentDictionary<string, byte[]> Files = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        public readonly HashSet<string> Unauthorized = new HashSet<string>(StringComparer.Ordinal);
        public volatile bool Down;
        public readonly ConcurrentQueue<string> Requests = new ConcurrentQueue<string>();

        public MockSkillsServer(int port)
        {
            Port = port;
            _listener = new TcpListener(IPAddress.Loopback, port);
        }

        public string Url(string path) => $"http://127.0.0.1:{Port}{path}";

        public void Start()
        {
            _listener.Start();
            Task.Run(async () =>
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => Handle(client));
                }
            });
        }

        public void Text(string path, string text) => Files[path] = Encoding.UTF8.GetBytes(text);

        /// <summary>A zip file with these entries (name, text).</summary>
        public static byte[] Zip(params (string Name, string Text)[] entries)
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                    foreach (var e in entries)
                        using (var w = new StreamWriter(zip.CreateEntry(e.Name).Open(), new UTF8Encoding(false)))
                            w.Write(e.Text);
                return ms.ToArray();
            }
        }

        private async Task Handle(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                var header = new MemoryStream();
                var one = new byte[1];
                while (true)
                {
                    if (await stream.ReadAsync(one, 0, 1) == 0) return;
                    header.WriteByte(one[0]);
                    var h = header.GetBuffer();
                    long len = header.Length;
                    if (len >= 4 && h[len - 4] == '\r' && h[len - 3] == '\n' && h[len - 2] == '\r' && h[len - 1] == '\n') break;
                }
                var requestLine = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
                var parts = requestLine.Split(' ');
                var path = parts.Length > 1 ? parts[1] : "/";
                Requests.Enqueue(path);
                string status;
                byte[] body;
                if (Down) { status = "503 Service Unavailable"; body = Encoding.ASCII.GetBytes("down"); }
                else if (Unauthorized.Contains(path)) { status = "401 Unauthorized"; body = Encoding.ASCII.GetBytes("login required"); }
                else if (Files.TryGetValue(path, out var bytes)) { status = "200 OK"; body = bytes; }
                else { status = "404 Not Found"; body = Encoding.ASCII.GetBytes("not found"); }
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, 0, head.Length);
                await stream.WriteAsync(body, 0, body.Length);
            }
        }
    }
}
