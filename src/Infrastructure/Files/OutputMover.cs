using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Infrastructure.Files;

public sealed record MovedOutputs(
    IReadOnlyList<string> FinalPaths,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Moves translation results from the per-job work directory into the user's output folder,
/// applying conflict policy (Rename / Overwrite / Skip) and deduplicating paths (F-03).
/// Never touches the original input PDF.
/// </summary>
public sealed class OutputMover
{
    public MovedOutputs MoveResults(
        TranslationResult result,
        string outputFolder,
        OutputConflictPolicy conflictPolicy = OutputConflictPolicy.Rename)
    {
        string targetDir = Path.GetFullPath(outputFolder);
        Directory.CreateDirectory(targetDir);

        var candidates = new List<string>();
        AddUnique(candidates, result.MonoPath);
        AddUnique(candidates, result.DualPath);
        AddUnique(candidates, result.NoWatermarkMonoPath);
        AddUnique(candidates, result.NoWatermarkDualPath);
        AddUnique(candidates, result.AutoGlossaryPath);

        var finalPaths = new List<string>();
        var warnings = new List<string>();

        foreach (string src in candidates)
        {
            if (!File.Exists(src))
            {
                warnings.Add($"Missing expected output file: {Path.GetFileName(src)}");
                continue;
            }

            string fileName = Path.GetFileName(src);
            string dest = Path.Combine(targetDir, fileName);

            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            {
                finalPaths.Add(dest);
                continue;
            }

            if (File.Exists(dest))
            {
                switch (conflictPolicy)
                {
                    case OutputConflictPolicy.Skip:
                        warnings.Add($"Skipped existing output file: {fileName}");
                        continue;
                    case OutputConflictPolicy.Overwrite:
                        File.Move(src, dest, overwrite: true);
                        finalPaths.Add(dest);
                        continue;
                    case OutputConflictPolicy.Rename:
                    default:
                        dest = ResolveUniquePath(targetDir, fileName);
                        break;
                }
            }

            MoveWithRetry(src, dest);
            finalPaths.Add(dest);
        }

        return new MovedOutputs(finalPaths, warnings);
    }

    private static void AddUnique(List<string> list, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string full = Path.GetFullPath(path);
        if (!list.Any(existing => string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(full);
        }
    }

    private static string ResolveUniquePath(string dir, string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; i < 10_000; i++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}-{Guid.NewGuid():N}{ext}");
    }

    private static void MoveWithRetry(string src, string dest)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                File.Move(src, dest, overwrite: false);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(200 * attempt);
            }
        }
    }
}
