using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Infrastructure.Backend;

/// <summary>
/// Launches pmt_bridge.py via JobObjectProcess with CREATE_NO_WINDOW, CREATE_SUSPENDED ->
/// AssignProcessToJobObject(KILL_ON_JOB_CLOSE) -> ResumeThread (F-07), stripping PDF2ZH_* env vars.
/// </summary>
public sealed class BridgeProcessLauncher
{
    public JobObjectProcess Launch(
        EngineDescriptor engine,
        BridgeBackendOptions options,
        string mode,
        string workingDirectory,
        IEnumerable<string>? extraArgs = null)
    {
        if (!File.Exists(engine.PythonPath))
            throw new FileNotFoundException("Engine Python executable not found.", engine.PythonPath);
        if (!File.Exists(options.BridgeScriptPath))
            throw new FileNotFoundException("Bridge script not found.", options.BridgeScriptPath);

        Directory.CreateDirectory(workingDirectory);

        var argParts = new List<string>
        {
            "-I", "-X", "utf8", "-B",
            Quote(options.BridgeScriptPath),
            "--engine-dir", Quote(engine.EngineDir),
            "--mode", mode,
            "--bridge-version", Quote(options.BridgeVersion)
        };
        if (extraArgs is not null)
        {
            argParts.AddRange(extraArgs);
        }

        var envOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PYTHONUTF8"] = "1",
            ["PYTHONIOENCODING"] = "utf-8",
            ["PYTHONDONTWRITEBYTECODE"] = "1",
            ["PYTHONNOUSERSITE"] = "1",
            ["BROWSER"] = "\"./runtime/pythonw.exe\" -c pass %s"
        };
        if (!string.IsNullOrWhiteSpace(options.HomeDirectoryOverride))
        {
            Directory.CreateDirectory(options.HomeDirectoryOverride);
            envOverrides["USERPROFILE"] = options.HomeDirectoryOverride;
            envOverrides["HOME"] = options.HomeDirectoryOverride;
        }

        string[] envRemovals = { "PDF2ZH_*" };
        return JobObjectProcess.StartWithPipes(
            engine.PythonPath,
            string.Join(" ", argParts),
            workingDirectory,
            envOverrides,
            envRemovals,
            killOnJobClose: true);
    }

    public static string Quote(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        return "\"" + value.Replace("\"", "\\\"") + "\"";
    }
}
