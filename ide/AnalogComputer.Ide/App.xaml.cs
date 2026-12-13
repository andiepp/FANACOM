using System.Globalization;
using System.Windows;

namespace AnalogComputer.Ide;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // --render <example index | .acpatch file> <png> [seconds] [peaks] [op] [eq|scaling] [rack] [dvm=NAME]: a picture after a run, then exit
        if (e.Args.Length >= 3 && e.Args[0] == "--render")
        {
            var w = new MainWindow { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0 };
            w.Show();
            double seconds = e.Args.Length >= 4 ? double.Parse(e.Args[3], CultureInfo.InvariantCulture) : 2;
            bool peaks = e.Args.Skip(4).Contains("peaks");
            bool op = e.Args.Skip(4).Contains("op");
            bool rack = e.Args.Skip(4).Contains("rack");
            string? probe = e.Args.Skip(4).FirstOrDefault(x => x.StartsWith("dvm=", StringComparison.Ordinal))?[4..];
            double? zoom = e.Args.Skip(4).FirstOrDefault(x => x.StartsWith("zoom=", StringComparison.Ordinal)) is { } zs
                ? double.Parse(zs[5..], CultureInfo.InvariantCulture) : null;
            w.Dispatcher.InvokeAsync(() =>
            {
                string? tab = e.Args.Skip(4).FirstOrDefault(x => x is "eq" or "scaling");
                w.RenderExample(e.Args[1], e.Args[2], seconds, peaks, op, tab, rack, probe, zoom);
                Shutdown();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        // --icon <file.ico> [preview.png]: draw the program's icon (all sizes), then exit
        if (e.Args.Length >= 2 && e.Args[0] == "--icon")
        {
            IconMaker.Write(e.Args[1]);
            if (e.Args.Length >= 3)
                System.IO.File.WriteAllBytes(e.Args[2], IconMaker.Preview());
            Shutdown();
            return;
        }
        // --selftest <result file>: the editing logic without clicking, then exit
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            var w = new MainWindow { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0 };
            w.Show();
            w.Dispatcher.InvokeAsync(() =>
            {
                var fails = w.SelfTest();
                System.IO.File.WriteAllText(e.Args[1], fails.Count == 0 ? "PASS\n" : "FAIL\n" + string.Join("\n", fails) + "\n");
                w.DiscardChanges();     // the test's patch: no question on closing
                w.Close();
                Shutdown(fails.Count == 0 ? 0 : 1);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        new MainWindow().Show();
    }
}
