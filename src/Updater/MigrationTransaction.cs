using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

/// <summary>
/// Helpers for v2.0.0+ multi-directory app package installation, v1.3.0 -> v2.0.0 migration
/// backup protection, and old app generation pruning. Pure C# 5 compatible.
/// </summary>
internal static class MigrationTransaction
{
    public const string MigrationKeepMarker = ".migration-keep";

    public static bool IsV2Package(string stagingDir)
    {
        if (string.IsNullOrWhiteSpace(stagingDir) || !Directory.Exists(stagingDir))
            return false;
        if (File.Exists(Path.Combine(stagingDir, PackageManifest.ManifestFileName)))
            return true;
        if (Directory.Exists(Path.Combine(stagingDir, "app")))
            return true;
        return false;
    }

    public static bool IsMajorMigration(string fromVersion, string toVersion)
    {
        Version fromVer = UpdateCoordinator.ParseSemver(fromVersion);
        Version toVer = UpdateCoordinator.ParseSemver(toVersion);
        if (fromVer == null || toVer == null) return false;
        return fromVer.Major < 2 && toVer.Major >= 2;
    }

    public static string ResolveStagedAppSubdir(string stagingDir, string targetVersion)
    {
        string norm = UpdateCoordinator.NormalizeVersion(targetVersion);
        if (!string.IsNullOrEmpty(norm))
        {
            string exact = Path.Combine(stagingDir, "app", norm);
            if (Directory.Exists(exact)) return "app/" + norm;
        }
        string appRoot = Path.Combine(stagingDir, "app");
        if (Directory.Exists(appRoot))
        {
            foreach (string dir in Directory.GetDirectories(appRoot))
            {
                if (File.Exists(Path.Combine(dir, "PDFMathTranslate.App.exe")))
                    return "app/" + Path.GetFileName(dir);
            }
        }
        return null;
    }

    public static void InstallAppTreeAtomic(string stagingDir, string installRoot, string relativeAppDir)
    {
        if (string.IsNullOrWhiteSpace(relativeAppDir))
            throw new InvalidOperationException("v2 앱 패키지 내부의 app/<version> 경로를 찾을 수 없습니다.");

        string normRel = relativeAppDir.Replace('\\', '/');
        if (!PackageManifest.IsSafeRelativePath(normRel))
            throw new InvalidOperationException("허용되지 않는 앱 경로입니다: " + normRel);

        string srcDir = Path.GetFullPath(Path.Combine(stagingDir, normRel.Replace('/', '\\')));
        if (!Directory.Exists(srcDir))
            throw new DirectoryNotFoundException("스테이징 폴더에 v2 앱 트리가 없습니다: " + srcDir);

        string destDir = Path.GetFullPath(Path.Combine(installRoot, normRel.Replace('/', '\\')));
        string destParent = Path.GetDirectoryName(destDir);
        Directory.CreateDirectory(destParent);
        UpdateCoordinator.AssertNotReparsePoint(destParent);

        string token = Guid.NewGuid().ToString("N").Substring(0, 8);
        string tempStage = destDir + ".staging-" + token;
        string prevDir = destDir + ".prev-" + token;

        try
        {
            CopyDirectoryRecursive(srcDir, tempStage);

            bool hadExisting = Directory.Exists(destDir);
            if (hadExisting)
            {
                MoveDirectoryWithRetry(destDir, prevDir);
            }

            try
            {
                MoveDirectoryWithRetry(tempStage, destDir);
            }
            catch
            {
                if (hadExisting && Directory.Exists(prevDir) && !Directory.Exists(destDir))
                {
                    try { MoveDirectoryWithRetry(prevDir, destDir); } catch { }
                }
                throw;
            }

            if (Directory.Exists(prevDir))
            {
                try { Directory.Delete(prevDir, true); } catch { }
            }
        }
        finally
        {
            if (Directory.Exists(tempStage))
            {
                try { Directory.Delete(tempStage, true); } catch { }
            }
        }
    }

    public static void MarkProtectedMigrationBackup(string backupDir, string fromVersion, string toVersion)
    {
        if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir)) return;
        string marker = Path.Combine(backupDir, MigrationKeepMarker);
        File.WriteAllText(marker, "from=" + fromVersion + "\nto=" + toVersion + "\ncreated=" + DateTime.UtcNow.ToString("O") + "\n", new UTF8Encoding(false));
    }

    public static bool IsProtectedMigrationBackup(string backupDir)
    {
        if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir)) return false;
        return File.Exists(Path.Combine(backupDir, MigrationKeepMarker));
    }

    public static void PruneOldAppVersions(string installRoot, string activeAppDir, string previousAppDir)
    {
        try
        {
            string appRoot = Path.Combine(Path.GetFullPath(installRoot), "app");
            if (!Directory.Exists(appRoot)) return;
            UpdateCoordinator.AssertNotReparsePoint(appRoot);

            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(activeAppDir))
                keep.Add(Path.GetFullPath(Path.Combine(installRoot, activeAppDir.Replace('/', '\\'))).TrimEnd('\\'));
            if (!string.IsNullOrEmpty(previousAppDir))
                keep.Add(Path.GetFullPath(Path.Combine(installRoot, previousAppDir.Replace('/', '\\'))).TrimEnd('\\'));

            foreach (string dir in Directory.GetDirectories(appRoot))
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\');
                if (keep.Contains(full)) continue;
                try { Directory.Delete(full, true); } catch { }
            }
        }
        catch { }
    }

    public static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            UpdateCoordinator.CopyFileWithRetry(file, destFile);
        }
        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string destSub = Path.Combine(destinationDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub);
        }
    }

    private static void MoveDirectoryWithRetry(string source, string destination)
    {
        for (int attempt = 1; attempt <= 15; attempt++)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch
            {
                if (attempt == 15) throw;
                Thread.Sleep(150);
            }
        }
    }
}
