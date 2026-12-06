using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Fixture executable that mimics pdf2zh.exe (--gui --server-port <port>) for isolated EngineManager probe tests.
class EngineManagerTests
{
    static void Assert(bool cond, string name)
    {
        if (!cond) throw new Exception("ASSERT FAILED: " + name);
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--gui")
        {
            return RunMockEngineServer(args);
        }
        try
        {
            RunSuite();
            Console.WriteLine("PASS: All EngineManager tests passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
    }

    static int RunMockEngineServer(string[] args)
    {
        int port = 7860;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "--server-port") int.TryParse(args[i + 1], out port);

        string dir = AppDomain.CurrentDomain.BaseDirectory;
        if (File.Exists(Path.Combine(dir, "FAIL_ON_START"))) return 2;

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        try
        {
            for (;;)
            {
                using (var client = listener.AcceptTcpClient())
                using (var stream = client.GetStream())
                {
                    stream.ReadTimeout = 2000;
                    try
                    {
                        var reader = new StreamReader(stream, Encoding.ASCII);
                        string line = reader.ReadLine();
                        if (line == null) continue;
                        while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                        string body = "{\"title\":\"PDFMathTranslate - PDF Translation with preserved formats\",\"components\":[],\"dependencies\":[]}";
                        byte[] resp = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\n\r\n" + body);
                        stream.Write(resp, 0, resp.Length);
                    }
                    catch (IOException) { }
                }
            }
        }
        finally { listener.Stop(); }
    }

    static string CreateEngineZip(string tempDir, string zipName, string pdfVer, string babelVer, bool failOnStart, bool unsafeEntry)
    {
        string stage = Path.Combine(tempDir, "pkg-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string eng = Path.Combine(stage, "pdf2zh");
        Directory.CreateDirectory(Path.Combine(eng, "runtime"));
        Directory.CreateDirectory(Path.Combine(eng, "site-packages\\pdf2zh_next-" + pdfVer + ".dist-info"));
        Directory.CreateDirectory(Path.Combine(eng, "site-packages\\babeldoc-" + babelVer + ".dist-info"));

        // Copy ourselves as mock pdf2zh.exe
        File.Copy(typeof(EngineManagerTests).Assembly.Location, Path.Combine(eng, "pdf2zh.exe"), true);
        File.WriteAllText(Path.Combine(eng, "_pystand_static.int"), "fixture");
        File.WriteAllText(Path.Combine(eng, "runtime\\python313.dll"), "fixture");
        File.WriteAllText(Path.Combine(eng, "offline_assets_test.zip"), "fixture");
        File.WriteAllText(Path.Combine(eng, "site-packages\\pdf2zh_next-" + pdfVer + ".dist-info\\METADATA"), "Name: pdf2zh-next\nVersion: " + pdfVer + "\n");
        File.WriteAllText(Path.Combine(eng, "site-packages\\babeldoc-" + babelVer + ".dist-info\\METADATA"), "Name: BabelDOC\nVersion: " + babelVer + "\n");
        if (failOnStart) File.WriteAllText(Path.Combine(eng, "FAIL_ON_START"), "1");

        string zipPath = Path.Combine(tempDir, zipName);
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.GetFiles(eng, "*", SearchOption.AllDirectories))
            {
                string rel = "pdf2zh/" + file.Substring(eng.Length + 1).Replace('\\', '/');
                archive.CreateEntryFromFile(file, rel);
            }
            if (unsafeEntry) archive.CreateEntry("pdf2zh/../../escaped.txt");
        }
        return zipPath;
    }

    static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static void RunSuite()
    {
        string work = Path.Combine(Path.GetTempPath(), "pmt-em-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(work);
        string appRoot = Path.Combine(work, "app");
        Directory.CreateDirectory(appRoot);

        int apiPort = GetFreePort();
        string baseUrl = "http://127.0.0.1:" + apiPort;

        string zipV2102 = CreateEngineZip(work, "pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip", "2.10.2", "0.7.1", false, false);
        string shaV2102 = EngineManager.ComputeSha256(zipV2102);

        string zipV2110 = CreateEngineZip(work, "pdf2zh-v2.11.0-BabelDOC-v0.8.0-with-assets-win64.zip", "2.11.0", "0.8.0", false, false);
        string shaV2110 = EngineManager.ComputeSha256(zipV2110);

        string zipBadRuntime = CreateEngineZip(work, "pdf2zh-v2.12.0-BabelDOC-v0.9.0-with-assets-win64.zip", "2.12.0", "0.9.0", true, false);
        string shaBadRuntime = EngineManager.ComputeSha256(zipBadRuntime);

        string zipTraversal = CreateEngineZip(work, "unsafe.zip", "2.11.0", "0.8.0", false, true);

        bool simulateRateLimit = false;
        var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        var stopServer = new CancellationTokenSource();
        var serverThread = new Thread(delegate()
        {
            while (!stopServer.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }
                try
                {
                    string path = ctx.Request.Url.AbsolutePath;
                    if (simulateRateLimit && path.StartsWith("/repos/"))
                    {
                        ctx.Response.StatusCode = 403;
                        byte[] err = Encoding.UTF8.GetBytes("{\"message\":\"API rate limit exceeded\"}");
                        ctx.Response.OutputStream.Write(err, 0, err.Length);
                    }
                    else if (path == "/repos/PDFMathTranslate-next/PDFMathTranslate-next/releases")
                    {
                        // Includes a prerelease (must be excluded), a release with multiple BabelDOC assets (must pick highest), and a release without win64 asset
                        string json = "[" +
                            "{\"tag_name\":\"v3.0.0-beta.1\",\"prerelease\":true,\"draft\":false,\"published_at\":\"2026-12-05T00:00:00Z\",\"html_url\":\"https://example/pre\",\"assets\":[{\"name\":\"pdf2zh-v3.0.0-beta.1-BabelDOC-v1.0.0-with-assets-win64.zip\",\"size\":100,\"browser_download_url\":\"" + baseUrl + "/dl/v2110\",\"digest\":\"sha256:" + shaV2110 + "\"}]}," +
                            "{\"tag_name\":\"v2.11.0\",\"prerelease\":false,\"draft\":false,\"published_at\":\"2026-12-01T00:00:00Z\",\"html_url\":\"https://example/v2110\",\"body\":\"Release notes 2.11.0\",\"assets\":[" +
                                "{\"name\":\"pdf2zh-v2.11.0-BabelDOC-v0.7.9-with-assets-win64.zip\",\"size\":100,\"browser_download_url\":\"" + baseUrl + "/dl/old\",\"digest\":\"sha256:" + shaV2102 + "\"}," +
                                "{\"name\":\"pdf2zh-v2.11.0-BabelDOC-v0.8.0-with-assets-win64.zip\",\"size\":200,\"browser_download_url\":\"" + baseUrl + "/dl/v2110\",\"digest\":\"sha256:" + shaV2110 + "\"}" +
                            "]}," +
                            "{\"tag_name\":\"v2.10.9\",\"prerelease\":false,\"draft\":false,\"published_at\":\"2026-11-20T00:00:00Z\",\"html_url\":\"https://example/v2109\",\"assets\":[{\"name\":\"pdf2zh-linux.tar.gz\",\"size\":50,\"browser_download_url\":\"" + baseUrl + "/dl/linux\"}]}," +
                            "{\"tag_name\":\"v2.10.2\",\"prerelease\":false,\"draft\":false,\"published_at\":\"2026-11-07T00:00:00Z\",\"html_url\":\"https://example/v2102\",\"assets\":[{\"name\":\"pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip\",\"size\":150,\"browser_download_url\":\"" + baseUrl + "/dl/v2102\",\"digest\":\"sha256:" + shaV2102 + "\"}]}" +
                        "]";
                        byte[] b = Encoding.UTF8.GetBytes(json);
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.OutputStream.Write(b, 0, b.Length);
                    }
                    else if (path == "/repos/PDFMathTranslate-next/PDFMathTranslate-next/releases/tags/v2.10.2")
                    {
                        string json = "{\"tag_name\":\"v2.10.2\",\"prerelease\":false,\"draft\":false,\"assets\":[{\"name\":\"pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64.zip\",\"size\":150,\"browser_download_url\":\"" + baseUrl + "/dl/v2102\",\"digest\":\"sha256:" + shaV2102 + "\"}]}";
                        byte[] b = Encoding.UTF8.GetBytes(json);
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.OutputStream.Write(b, 0, b.Length);
                    }
                    else if (path == "/repos/PDFMathTranslate-next/PDFMathTranslate-next/releases/tags/v2.10.9")
                    {
                        string json = "{\"tag_name\":\"v2.10.9\",\"prerelease\":false,\"draft\":false,\"assets\":[{\"name\":\"pdf2zh-linux.tar.gz\",\"size\":50,\"browser_download_url\":\"" + baseUrl + "/dl/linux\"}]}";
                        byte[] b = Encoding.UTF8.GetBytes(json);
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.OutputStream.Write(b, 0, b.Length);
                    }
                    else if (path == "/repos/july0718/PDFMathTranslate-Desktop/releases/latest")
                    {
                        string json = "{\"tag_name\":\"v2.9.0\",\"published_at\":\"2026-12-10T00:00:00Z\",\"body\":\"New desktop features\",\"html_url\":\"https://github.com/july0718/PDFMathTranslate-Desktop/releases/tag/v2.9.0\"}";
                        byte[] b = Encoding.UTF8.GetBytes(json);
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.OutputStream.Write(b, 0, b.Length);
                    }
                    else if (path == "/dl/v2102" || path == "/dl/v2110" || path == "/dl/v2120")
                    {
                        string f = path == "/dl/v2102" ? zipV2102 : (path == "/dl/v2110" ? zipV2110 : zipBadRuntime);
                        byte[] bytes = File.ReadAllBytes(f);
                        ctx.Response.ContentLength64 = bytes.Length;
                        ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    }
                    else
                    {
                        ctx.Response.StatusCode = 404;
                    }
                }
                finally { try { ctx.Response.OutputStream.Close(); } catch { } }
            }
        });
        serverThread.IsBackground = true;
        serverThread.Start();

        try
        {
            var mgr = new EngineManager(appRoot, baseUrl);

            // 1. Seed legacy v1.0.0 layout and verify auto-detection
            string legacyDir = Path.Combine(appRoot, @"runtime\pdf2zh");
            EngineManager.ExtractZipSafely(zipV2102, Path.Combine(appRoot, "runtime"));
            var legacyInfo = mgr.GetInstalledEngine();
            Assert(legacyInfo.IsLegacyLayout && legacyInfo.Tag == "v2.10.2" && legacyInfo.BabelDocVersion == "v0.7.1", "legacy v1.0.0 layout detection");

            // 2. Latest version lookup: prerelease excluded, highest BabelDOC asset selected, linux-only release skipped
            var check = mgr.CheckEngineUpdates(true);
            Assert(check.Latest != null && check.Latest.Tag == "v2.11.0", "prerelease excluded and latest stable selected");
            Assert(check.Latest.BabelDocVersion == "v0.8.0", "highest BabelDOC asset selected among multiple assets");
            Assert(check.Latest.Compatibility == CompatibilityStatus.Unverified, "unverified compatibility status for new version");
            Assert(check.HasNewerVersion, "newer version detected");
            Assert(check.AvailableReleases.Count == 2, "release without compatible win64 asset skipped");

            // 3. Cached lookup
            var cached = mgr.CheckEngineUpdates(false);
            Assert(cached.FromCache && cached.Latest.Tag == "v2.11.0", "24h release cache hit");

            // 4. Specific tag lookup + missing compatible asset error
            var specific = mgr.GetReleaseByTag("v2.10.2");
            Assert(specific.Tag == "v2.10.2" && specific.Compatibility == CompatibilityStatus.Compatible, "specific tag lookup");
            bool missingAssetCaught = false;
            try { mgr.GetReleaseByTag("v2.10.9"); } catch (InvalidOperationException) { missingAssetCaught = true; }
            Assert(missingAssetCaught, "missing compatible asset rejected");

            // 5. Rate limit graceful fallback to cache
            simulateRateLimit = true;
            var rateLimited = mgr.CheckEngineUpdates(true);
            Assert(rateLimited.Latest != null && rateLimited.ErrorMessage.Contains("요청 제한"), "GitHub API rate limit handled with cache fallback");
            simulateRateLimit = false;

            // 6. ZIP path-traversal rejection
            bool traversalCaught = false;
            try { EngineManager.ExtractZipSafely(zipTraversal, Path.Combine(work, "unsafe-out")); } catch (InvalidOperationException) { traversalCaught = true; }
            Assert(traversalCaught, "ZIP path traversal rejected");

            // 7. SHA-256 mismatch and missing SHA-256 rejected
            bool shaMismatchCaught = false;
            try { mgr.DownloadWithRetry(baseUrl + "/dl/v2110", Path.Combine(work, "bad.zip"), new string('0', 64), null, CancellationToken.None); } catch (InvalidOperationException) { shaMismatchCaught = true; }
            Assert(shaMismatchCaught, "SHA-256 mismatch rejected");
            bool shaMissingCaught = false;
            try { mgr.DownloadWithRetry(baseUrl + "/dl/v2110", Path.Combine(work, "bad2.zip"), "", null, CancellationToken.None); } catch (InvalidOperationException) { shaMissingCaught = true; }
            Assert(shaMissingCaught, "missing SHA-256 rejected");

            // 8. Safe engine update v2.10.2 -> v2.11.0 (with isolated probe)
            bool stopped = false, started = false;
            mgr.InstallOrUpdateEngine(check.Latest, () => { stopped = true; }, () => { started = true; }, null, null, CancellationToken.None);
            var afterUpdate = mgr.GetInstalledEngine();
            Assert(stopped && started && afterUpdate.Tag == "v2.11.0" && afterUpdate.PreviousTag == "v2.10.2", "safe engine update with probe and previous version preserved");

            // 9. Broken new engine (fails probe on start) -> rejected before switching active engine!
            var brokenRelease = new EngineReleaseInfo
            {
                Tag = "v2.12.0",
                BabelDocVersion = "v0.9.0",
                AssetName = "pdf2zh-v2.12.0-BabelDOC-v0.9.0-with-assets-win64.zip",
                DownloadUrl = baseUrl + "/dl/v2120",
                Sha256 = shaBadRuntime,
                Compatibility = CompatibilityStatus.Unverified
            };
            bool brokenRejected = false;
            try { mgr.InstallOrUpdateEngine(brokenRelease, () => { throw new Exception("should not stop active server on failed probe"); }, null, null, null, CancellationToken.None); }
            catch { brokenRejected = true; }
            Assert(brokenRejected && mgr.GetInstalledEngine().Tag == "v2.11.0", "broken engine fails probe without touching active engine");

            // 10. Automatic rollback when activation callback fails
            bool activationFailed = false;
            try { mgr.InstallOrUpdateEngine(specific, () => { }, () => { throw new Exception("simulated startup crash"); }, null, null, CancellationToken.None); }
            catch (InvalidOperationException ex) { activationFailed = ex.Message.Contains("자동 복구"); }
            Assert(activationFailed && mgr.GetInstalledEngine().Tag == "v2.11.0", "automatic rollback on activation failure");

            // 11. Manual rollback to previous version (v2.11.0 -> v2.10.2)
            mgr.RollbackToPrevious(() => { }, () => { }, null);
            Assert(mgr.GetInstalledEngine().Tag == "v2.10.2", "manual rollback to previous version");

            // 12. Desktop App self-update check
            var appUpdate = mgr.CheckDesktopAppUpdate(true);
            Assert(appUpdate.HasUpdate && appUpdate.LatestVersion == "v2.9.0" && appUpdate.CurrentVersion == "v" + EngineManager.DefaultAppVersion, "desktop app self-update check");

            // 13. Offline / unreachable API check (never crashes)
            var offlineMgr = new EngineManager(Path.Combine(work, "offline-app"), "http://127.0.0.1:1");
            var offlineRes = offlineMgr.CheckEngineUpdates(true);
            Assert(!string.IsNullOrEmpty(offlineRes.ErrorMessage) && offlineRes.Stable != null, "offline API failure handled gracefully");
        }
        finally
        {
            stopServer.Cancel();
            try { listener.Stop(); } catch { }
            try { Directory.Delete(work, true); } catch { }
        }
    }
}
