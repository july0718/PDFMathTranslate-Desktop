using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PDFMathTranslate.App.Views;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Infrastructure;
using PDFMathTranslate.Infrastructure.Logging;

namespace PDFMathTranslate.App;

/// <summary>
/// Application composition root: DI host, file logging, and install-path-hashed single-instance mutex.
/// </summary>
public sealed class Bootstrapper : IAsyncDisposable
{
    private readonly IHost _host;
    private Mutex? _singleInstanceMutex;

    public IServiceProvider Services => _host.Services;
    public string InstallRoot { get; }
    public string UserDataRoot { get; }
    public string AppVersion { get; }
    public string SingleInstanceMutexName { get; }
    public string? ProbeShellOutputPath { get; }

    private Bootstrapper(
        IHost host,
        string installRoot,
        string userDataRoot,
        string appVersion,
        string singleInstanceMutexName,
        string? probeShellOutputPath)
    {
        _host = host;
        InstallRoot = installRoot;
        UserDataRoot = userDataRoot;
        AppVersion = appVersion;
        SingleInstanceMutexName = singleInstanceMutexName;
        ProbeShellOutputPath = probeShellOutputPath;
    }

    public static Bootstrapper Create(string[] args)
    {
        string installRoot = ResolveInstallRoot(args);
        string userDataRoot = ResolveUserDataRoot(args, installRoot);
        string? probeOut = GetArgValue(args, "--probe-shell");
        string appVersion = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "0.0.0";
        int plusIdx = appVersion.IndexOf('+');
        if (plusIdx > 0) appVersion = appVersion[..plusIdx];

        string mutexName = ComputeSingleInstanceMutexName(installRoot);
        string logDir = Path.Combine(userDataRoot, "logs");

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new AppFileLoggerProvider(logDir));

        builder.Services.AddSingleton<IClock, SystemClock>();
        builder.Services.AddSingleton(new ShellContext(appVersion, installRoot, userDataRoot));
        builder.Services.AddSingleton<MainWindow>();

        IHost host = builder.Build();
        return new Bootstrapper(host, installRoot, userDataRoot, appVersion, mutexName, probeOut);
    }

    public bool TryAcquireSingleInstance()
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            return false;
        }
        return true;
    }

    public Task StartAsync(CancellationToken ct = default) => _host.StartAsync(ct);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _host.StopAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ignore shutdown timeout during exit.
        }
        _host.Dispose();
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    public static string ComputeSingleInstanceMutexName(string installRoot)
    {
        string normalized = Path.GetFullPath(installRoot).TrimEnd('\\', '/').ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        string shortHash = Convert.ToHexString(hash)[..16].ToLowerInvariant();
        return $"Local\\PDFMathTranslateDesktop.App.{shortHash}";
    }

    private static string ResolveInstallRoot(string[] args)
    {
        string? fromArg = GetArgValue(args, "--install-root");
        if (!string.IsNullOrWhiteSpace(fromArg))
        {
            return Path.GetFullPath(fromArg);
        }

        string baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        // Standard v2 layout: <installRoot>\app\<ver>\PDFMathTranslate.App.exe
        DirectoryInfo? dir = new(baseDir);
        if (dir.Parent is { Name: "app" } appParent && appParent.Parent is not null)
        {
            return appParent.Parent.FullName;
        }
        return baseDir;
    }

    private static string ResolveUserDataRoot(string[] args, string installRoot)
    {
        string? fromArg = GetArgValue(args, "--userdata");
        if (!string.IsNullOrWhiteSpace(fromArg))
        {
            return Path.GetFullPath(fromArg);
        }

        string? fromEnv = Environment.GetEnvironmentVariable("PMT_USERDATA_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return Path.GetFullPath(fromEnv);
        }

        return Path.Combine(installRoot, "userdata");
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }
}

public sealed record ShellContext(
    string AppVersion,
    string InstallRoot,
    string UserDataRoot,
    PDFMathTranslate.Core.Domain.EngineDescriptor? Engine = null);
