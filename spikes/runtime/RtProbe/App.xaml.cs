using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace RtProbe;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        string runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        string wpfDir = Path.GetDirectoryName(typeof(Window).Assembly.Location) ?? "";
        string report = $"framework={RuntimeInformation.FrameworkDescription}\nruntimeDir={runtimeDir}\nwpfDir={wpfDir}\n" +
                        $"process={Environment.ProcessPath}\nDOTNET_ROOT={Environment.GetEnvironmentVariable("DOTNET_ROOT")}\n";
        int i = Array.IndexOf(e.Args, "--probe");
        if (i >= 0 && i + 1 < e.Args.Length)
        {
            // Show a real window briefly so WPF rendering is exercised, then exit.
            var w = new Window { Title = "RtProbe", Width = 320, Height = 160, Content = new TextBlock { Text = report } };
            w.ContentRendered += (_, _) => { File.WriteAllText(e.Args[i + 1], report + "rendered=true\n"); Shutdown(0); };
            w.Show();
            return;
        }
        new Window { Title = "RtProbe", Width = 640, Height = 240, Content = new TextBlock { Text = report } }.Show();
    }
}
