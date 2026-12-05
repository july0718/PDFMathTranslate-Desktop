using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

class Fixture
{
    static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--child") { Thread.Sleep(90000); return; }
        bool foreign = args.Length > 0 && args[0] == "--foreign";
        using (var listener = new Scope())
        using (var child = Process.Start(Process.GetCurrentProcess().MainModule.FileName, "--child"))
        {
            File.WriteAllText("fixture-pids.txt", Process.GetCurrentProcess().Id + " " + child.Id);
            Console.WriteLine("fixture stdout");
            Console.Error.WriteLine("fixture stderr");
            Console.WriteLine("browser=" + Environment.GetEnvironmentVariable("BROWSER"));
            for (;;)
            {
                string path;
                using (var socket = listener.Server.AcceptTcpClient())
                using (var stream = socket.GetStream())
                {
                    stream.ReadTimeout = 2500;
                    try
                    {
                        var reader = new StreamReader(stream, Encoding.ASCII);
                        path = reader.ReadLine();
                        if (path == null) continue;
                        while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                        string body = path.Contains("dual.pdf") ? "%PDF-1.7\n0123456789\n%%EOF\n" :
                            (path.Contains("/gradio_api/queue/status") ? "{\"msg\":\"estimation\",\"queue_size\":1}" :
                            (foreign ? "{\"title\":\"Other\"}" : "{\"title\":\"PDFMathTranslate - PDF Translation with preserved formats\",\"components\":[],\"dependencies\":[]}"));
                        byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: " +
                             (path.Contains("dual.pdf") ? "application/pdf" : "application/json") +
                             "\r\nContent-Length: " + body.Length + "\r\n\r\n" + body);
                        stream.Write(response, 0, response.Length);
                    }
                    catch (IOException) { continue; }
                }
                if (path.Contains("/fixture-stop")) { child.Kill(); child.WaitForExit(); return; }
            }
        }
    }
    sealed class Scope : IDisposable
    {
        public TcpListener Server = new TcpListener(IPAddress.Loopback, 39641);
        public Scope() { Server.Start(); }
        public void Dispose() { Server.Stop(); }
    }
}
