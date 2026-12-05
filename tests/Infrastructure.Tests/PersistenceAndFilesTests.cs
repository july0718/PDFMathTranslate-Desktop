using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Infrastructure.Files;
using PDFMathTranslate.Infrastructure.Persistence;
using Xunit;

namespace PDFMathTranslate.Infrastructure.Tests;

/// <summary>
/// UT-SET-01, UT-SET-02, IT-SEC-01, PdfInspector, and OutputMover tests.
/// All tests operate strictly inside temporary folders (never touching production install/userdata).
/// </summary>
public sealed class PersistenceAndFilesTests
{
    [Fact]
    public async Task UT_SET_01_JsonSettingsStore_RoundTripsAndPreservesUnknownFields()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utset01-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            string rawJson = """
            {
              "schemaVersion": 1,
              "ui": { "language": "en", "theme": "Dark", "minimizeToTray": false, "notifyOnComplete": true },
              "futureFlag": "preserve-me",
              "futureNumber": 99
            }
            """;
            await File.WriteAllTextAsync(settingsPath, rawJson, new UTF8Encoding(false));

            var store = new JsonSettingsStore(tempDir);
            AppSettings loaded = await store.LoadAsync(CancellationToken.None);
            Assert.False(store.LastLoadWasCorrupt);
            Assert.Equal("en", loaded.Ui.Language);
            Assert.Equal("Dark", loaded.Ui.Theme);
            Assert.NotNull(loaded.ExtensionData);
            Assert.Equal("preserve-me", loaded.ExtensionData!["futureFlag"].GetString());

            await store.SaveAsync(loaded, CancellationToken.None);
            AppSettings reloaded = await store.LoadAsync(CancellationToken.None);
            Assert.Equal("en", reloaded.Ui.Language);
            Assert.Equal("preserve-me", reloaded.ExtensionData!["futureFlag"].GetString());
            Assert.Equal(99, reloaded.ExtensionData["futureNumber"].GetInt32());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task UT_SET_02_JsonSettingsStore_CorruptJsonCreatesBackupAndLoadsDefaults()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-utset02-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            await File.WriteAllTextAsync(settingsPath, "{ broken json !!!", new UTF8Encoding(false));

            var store = new JsonSettingsStore(tempDir);
            AppSettings loaded = await store.LoadAsync(CancellationToken.None);

            Assert.True(store.LastLoadWasCorrupt);
            Assert.NotNull(store.LastCorruptBackupPath);
            Assert.True(File.Exists(store.LastCorruptBackupPath));
            Assert.Equal(1, loaded.SchemaVersion);
            Assert.Equal("ko", loaded.Ui.Language);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task IT_SEC_01_DpapiSecretStore_RoundTrips_NoPlaintext_AndUsesExactDoc09Entropy()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-itsec01-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string key = "provider/11111111-1111-1111-1111-111111111111/openai_api_key";
            const string secretValue = "sk-dpapi-test-secret-value-987654";

            var store = new DpapiSecretStore(tempDir);
            await store.SetAsync(key, secretValue, CancellationToken.None);

            Assert.Equal(secretValue, await store.GetAsync(key, CancellationToken.None));
            Assert.Contains(key, await store.ListKeysAsync(CancellationToken.None));

            // Raw file must NOT contain plaintext secret
            byte[] rawBytes = await File.ReadAllBytesAsync(store.SecretsFilePath);
            string rawText = Encoding.UTF8.GetString(rawBytes);
            Assert.DoesNotContain(secretValue, rawText, StringComparison.Ordinal);

            // Verify exact doc 09 entropy: SHA256("PDFMathTranslate-Desktop/secrets/v1") + CurrentUser
            byte[] expectedEntropy = SHA256.HashData(Encoding.UTF8.GetBytes("PDFMathTranslate-Desktop/secrets/v1"));
            byte[] decrypted = ProtectedData.Unprotect(rawBytes, expectedEntropy, DataProtectionScope.CurrentUser);
            string decryptedJson = Encoding.UTF8.GetString(decrypted);
            Assert.Contains(secretValue, decryptedJson, StringComparison.Ordinal);

            await store.DeleteAsync(key, CancellationToken.None);
            Assert.Null(await store.GetAsync(key, CancellationToken.None));
            Assert.Empty(await store.ListKeysAsync(CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PdfInspector_DetectsPageCount_AndAllowsUnknownCountWithoutBlocking()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-pdfinsp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var inspector = new PdfInspector();

            string validPdf = Path.Combine(tempDir, "valid.pdf");
            await File.WriteAllTextAsync(validPdf, "%PDF-1.7\n1 0 obj\n<< /Type /Pages /Count 12 >>\nendobj\n%%EOF\n", Encoding.ASCII);
            PdfDocumentInfo info1 = await inspector.InspectAsync(validPdf, CancellationToken.None);
            Assert.True(info1.IsValidPdfHeader);
            Assert.False(info1.IsLikelyEncrypted);
            Assert.Equal(12, info1.PageCount);

            // Object-stream style PDF where /Count is compressed and not visible in plain text -> PageCount = null, still valid!
            string objStreamPdf = Path.Combine(tempDir, "objstm.pdf");
            await File.WriteAllTextAsync(objStreamPdf, "%PDF-1.5\n1 0 obj\n<< /Type /ObjStm /N 3 >>\nstream\ncompressed-bytes\nendstream\nendobj\n%%EOF\n", Encoding.ASCII);
            PdfDocumentInfo info2 = await inspector.InspectAsync(objStreamPdf, CancellationToken.None);
            Assert.True(info2.IsValidPdfHeader);
            Assert.Null(info2.PageCount);

            string notPdf = Path.Combine(tempDir, "fake.pdf");
            await File.WriteAllTextAsync(notPdf, "not a pdf at all", Encoding.ASCII);
            PdfDocumentInfo info3 = await inspector.InspectAsync(notPdf, CancellationToken.None);
            Assert.False(info3.IsValidPdfHeader);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OutputMover_RenamesConflicts_AndDeduplicatesPaths()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pmt-mover-{Guid.NewGuid():N}");
        string workDir = Path.Combine(tempDir, "work");
        string outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(outDir);
        try
        {
            string mono = Path.Combine(workDir, "paper.ko.mono.pdf");
            string dual = Path.Combine(workDir, "paper.ko.dual.pdf");
            File.WriteAllText(mono, "%PDF-1.4 mono");
            File.WriteAllText(dual, "%PDF-1.4 dual");

            // Pre-existing file triggers Rename conflict policy
            File.WriteAllText(Path.Combine(outDir, "paper.ko.mono.pdf"), "existing");

            var result = new TranslationResult(
                MonoPath: mono,
                DualPath: dual,
                NoWatermarkMonoPath: mono, // duplicate (F-03)
                NoWatermarkDualPath: dual, // duplicate (F-03)
                AutoGlossaryPath: null,
                TotalSeconds: 1.0,
                PeakMemoryBytes: null,
                TokenUsage: null);

            var mover = new OutputMover();
            MovedOutputs moved = mover.MoveResults(result, outDir, OutputConflictPolicy.Rename);

            Assert.Equal(2, moved.FinalPaths.Count);
            Assert.Contains(moved.FinalPaths, p => p.EndsWith("paper.ko.mono (2).pdf", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(moved.FinalPaths, p => p.EndsWith("paper.ko.dual.pdf", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
