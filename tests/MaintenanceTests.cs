using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

class MaintenanceTests
{
    static void Assert(bool cond, string name)
    {
        if (!cond) throw new Exception("ASSERT FAILED: " + name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        try
        {
            RunSuite();
            Console.WriteLine("PASS: All MaintenanceCore tests passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
    }

    static void SeedFakeInstall(string root, string version)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, @"runtime\versions\v2.10.2\pdf2zh\runtime"));
        Directory.CreateDirectory(Path.Combine(root, @"runtime\versions\v2.10.2\pdf2zh\site-packages\pdf2zh_next-2.10.2.dist-info"));
        Directory.CreateDirectory(Path.Combine(root, @"runtime\versions\v2.10.2\pdf2zh\site-packages\babeldoc-0.7.1.dist-info"));
        Directory.CreateDirectory(Path.Combine(root, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh_files"));
        Directory.CreateDirectory(Path.Combine(root, @"backups\app\v1.2.0"));
        Directory.CreateDirectory(Path.Combine(root, @"updates\app\cache"));
        Directory.CreateDirectory(Path.Combine(root, @"updates\app\staging\tmp1"));
        Directory.CreateDirectory(Path.Combine(root, "logs"));
        Directory.CreateDirectory(Path.Combine(root, "WebView2"));

        foreach (var f in UpdateCoordinator.RequiredAppFiles)
        {
            File.WriteAllText(Path.Combine(root, f), "app-" + version);
            File.WriteAllText(Path.Combine(root, @"backups\app\v1.2.0\" + f), "backup-1.2.0");
        }
        File.WriteAllText(Path.Combine(root, "engine-manifest.json"), "{\"manifestVersion\":1,\"desktopAppVersion\":\"" + version + "\"}");
        File.WriteAllText(Path.Combine(root, @"backups\app\v1.2.0\engine-manifest.json"), "{\"manifestVersion\":1,\"desktopAppVersion\":\"1.2.0\"}");
        File.WriteAllText(Path.Combine(root, "desktop-install.json"), "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"" + version + "\",\"activeTag\":\"v2.10.2\"}");
        File.WriteAllText(Path.Combine(root, @"runtime\active-engine.json"), "{\"format\":1,\"activeTag\":\"v2.10.2\",\"babelDocVersion\":\"v0.7.1\",\"activeExePath\":\"runtime\\\\versions\\\\v2.10.2\\\\pdf2zh\\\\pdf2zh.exe\"}");

        string eng = Path.Combine(root, @"runtime\versions\v2.10.2\pdf2zh");
        File.WriteAllText(Path.Combine(eng, "pdf2zh.exe"), "engine-bin");
        File.WriteAllText(Path.Combine(eng, "_pystand_static.int"), "int");
        File.WriteAllText(Path.Combine(eng, @"runtime\python313.dll"), "py");
        File.WriteAllText(Path.Combine(eng, "offline_assets_test.zip"), "assets");
        File.WriteAllText(Path.Combine(eng, @"site-packages\pdf2zh_next-2.10.2.dist-info\METADATA"), "Version: 2.10.2\n");
        File.WriteAllText(Path.Combine(eng, @"site-packages\babeldoc-0.7.1.dist-info\METADATA"), "Version: 0.7.1\n");
        File.WriteAllText(Path.Combine(eng, @"pdf2zh_files\important.dual.pdf"), "MY-TRANSLATED-PDF-CONTENT");
        File.WriteAllText(Path.Combine(root, @"updates\app\staging\tmp1\junk.bin"), new string('X', 4096));
        for (int i = 0; i < 8; i++) File.WriteAllText(Path.Combine(root, @"logs\desktop-" + i + ".log"), "log-" + i);
        File.WriteAllText(Path.Combine(root, @"WebView2\profile.dat"), "wv2-profile");
        File.WriteAllText(Path.Combine(root, "unrelated-user-note.txt"), "do-not-delete-unrelated");
    }

    static void RunSuite()
    {
        string work = Path.Combine(Path.GetTempPath(), "pmt-maint-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string testSubKey = @"Software\PDFMathTranslate-Desktop-Test-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        Directory.CreateDirectory(work);

        try
        {
            string root1 = Path.Combine(work, "inst1");
            string desk = Path.Combine(work, "Desktop");
            string menu = Path.Combine(work, "Programs");
            SeedFakeInstall(root1, "1.3.0");

            // 1. System critical path guard
            Assert(RuntimeEnvironmentCheck.IsSystemCriticalPath(@"C:\"), "drive root blocked");
            Assert(RuntimeEnvironmentCheck.IsSystemCriticalPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), "Windows dir blocked");
            Assert(!RuntimeEnvironmentCheck.IsSystemCriticalPath(root1), "normal app path allowed");

            // 2. HKCU Installed Apps registration, update, and unregister (isolated test subkey)
            InstallRegistry.Register(root1, "1.2.0", testSubKey);
            Assert(InstallRegistry.ReadDisplayVersion(testSubKey) == "1.2.0", "HKCU registry registered v1.2.0");
            InstallRegistry.Register(root1, "1.3.0", testSubKey);
            Assert(InstallRegistry.ReadDisplayVersion(testSubKey) == "1.3.0", "HKCU DisplayVersion updated without duplication");
            Assert(InstallRegistry.ReadInstallLocation(testSubKey) == root1, "HKCU InstallLocation matches");

            // 3. Diagnostics & Sanitized Report
            var diag = EnvironmentDiagnostics.RunAll(root1, false, testSubKey);
            Assert(diag.Count >= 9, "diagnostics ran all core checks");
            string report = EnvironmentDiagnostics.ExportSanitizedReport(diag);
            Assert(!report.Contains(Environment.UserName), "sanitized diagnostics report strips username");

            // 4. Storage analysis & safe cleanup (blocks during active transaction!)
            var st = StorageManager.Analyze(root1);
            Assert(st.ActiveEngineBytes > 0 && st.TranslatedPdfsBytes > 0 && st.TempStagingBytes >= 4096, "storage breakdown accurate");
            UpdateCoordinator.WriteState(root1, new UpdateTransactionState { State = "Replacing", FromVersion = "1.2.0", ToVersion = "1.3.0" });
            bool blockedTx = false;
            try { StorageManager.CleanupTempAndCache(root1); } catch (InvalidOperationException) { blockedTx = true; }
            Assert(blockedTx, "temp cleanup blocked during incomplete update transaction");
            UpdateCoordinator.WriteState(root1, new UpdateTransactionState { State = "Committed" });
            long freed = StorageManager.CleanupTempAndCache(root1);
            Assert(freed >= 4096, "temp and cache cleaned up safely");
            long freedLogs = StorageManager.CleanupOldLogs(root1, 5);
            Assert(freedLogs > 0 && Directory.GetFiles(Path.Combine(root1, "logs"), "*.log").Length == 5, "old logs cleaned keeping newest 5");
            Assert(File.Exists(Path.Combine(root1, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\important.dual.pdf")), "translated PDF untouched by storage cleanup");

            // 5. Repair: delete Desktop.exe, Core DLL, and desktop-install.json -> repair from backup
            File.Delete(Path.Combine(root1, "PDFMathTranslate-Desktop.exe"));
            File.Delete(Path.Combine(root1, "Microsoft.Web.WebView2.Core.dll"));
            File.Delete(Path.Combine(root1, "desktop-install.json"));
            RepairManager.RepairAppFromDirectoryOrBackup(root1, null, "1.3.0", testSubKey, desk, menu);
            Assert(File.Exists(Path.Combine(root1, "PDFMathTranslate-Desktop.exe")), "repair restored Desktop.exe");
            Assert(File.Exists(Path.Combine(root1, "Microsoft.Web.WebView2.Core.dll")), "repair restored WebView2 Core DLL");
            Assert(File.Exists(Path.Combine(root1, "desktop-install.json")), "repair restored desktop-install.json");
            Assert(Directory.GetFiles(desk, "*.lnk").Length == 1, "repair created Desktop shortcut");

            // Create unrelated shortcut on Desktop to verify Uninstall leaves it untouched
            string unrelatedLnk = ShortcutHelper.CreateOrKeepShortcut(desk, @"C:\Windows\notepad.exe", @"C:\Windows", "Other App", "Other");

            // 6. Uninstall Mode 1 (AppOnly): removes app + owned shortcut + registry, preserves engine, PDFs, unrelated files & shortcuts
            var res1 = UninstallManager.Execute(root1, new UninstallOptions
            {
                Mode = UninstallMode.AppOnly,
                DesktopDirectory = desk,
                StartMenuDirectory = menu,
                RegistrySubKey = testSubKey
            });
            Assert(res1.Success, "Uninstall AppOnly succeeded");
            Assert(!File.Exists(Path.Combine(root1, "PDFMathTranslate-Desktop.exe")), "AppOnly removed Desktop.exe");
            Assert(File.Exists(Path.Combine(root1, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh.exe")), "AppOnly preserved engine");
            Assert(File.Exists(Path.Combine(root1, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\important.dual.pdf")), "AppOnly preserved translated PDF");
            Assert(File.Exists(Path.Combine(root1, "unrelated-user-note.txt")), "AppOnly preserved unrelated file");
            Assert(File.Exists(unrelatedLnk), "AppOnly preserved unrelated shortcut");
            Assert(InstallRegistry.ReadDisplayVersion(testSubKey) == null, "AppOnly removed HKCU registry entry");

            // 7. Uninstall Mode 2 (AppAndEngine): preserves translated PDFs safely to PreservedOutputsDir BEFORE deleting engine!
            string root2 = Path.Combine(work, "inst2");
            string preservedDir = Path.Combine(work, "preserved-pdfs");
            SeedFakeInstall(root2, "1.3.0");
            var res2 = UninstallManager.Execute(root2, new UninstallOptions
            {
                Mode = UninstallMode.AppAndEngine,
                DesktopDirectory = desk,
                StartMenuDirectory = menu,
                SkipRegistry = true,
                PreservedOutputsDir = preservedDir
            });
            Assert(res2.Success, "Uninstall AppAndEngine succeeded");
            Assert(!Directory.Exists(Path.Combine(root2, "runtime")), "AppAndEngine removed runtime directory");
            Assert(File.Exists(Path.Combine(preservedDir, "important.dual.pdf")) &&
                   File.ReadAllText(Path.Combine(preservedDir, "important.dual.pdf")) == "MY-TRANSLATED-PDF-CONTENT",
                   "AppAndEngine safely preserved translated PDFs before removing engine");

            // 8. Uninstall refuses invalid/non-app directory & system path
            bool badPathBlocked = false;
            try { UninstallManager.Execute(Path.Combine(work, "not-an-app"), new UninstallOptions { Mode = UninstallMode.AppOnly, SkipRegistry = true }); }
            catch (InvalidOperationException) { badPathBlocked = true; }
            Assert(badPathBlocked, "Uninstall rejected non-app directory");
        }
        finally
        {
            InstallRegistry.Unregister(testSubKey);
            try { Directory.Delete(work, true); } catch { }
        }
    }
}
