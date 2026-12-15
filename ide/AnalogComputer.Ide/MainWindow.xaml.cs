using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AnalogComputer.Engine;
using AnalogComputer.Panel;
using Microsoft.Win32;

namespace AnalogComputer.Ide;

public partial class MainWindow : Window
{
    private readonly Simulator sim = new();
    private Board? board;                // connected: the display shows the board, both machines get every change

    /// <summary>The machine the display shows: the board when connected, else the SIM.</summary>
    private IMachine Machine => board ?? (IMachine)sim;

    /// <summary>A change for the machines: the SIM always (so it is ready when the board goes), the board when connected.</summary>
    private void Each(Action<IMachine> action)
    {
        action(sim);
        if (board is not null)
            action(board);
    }
    private readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stack<string> undo = new();
    private readonly Stack<string> redo = new();
    private readonly List<(Button Button, ElementType Type, int Sign)> paletteButtons = [];
    private PanelDocument doc = new();
    private string? path;
    private bool dirty;
    private bool loading;

    // the scope's time base; 0 = the OP time
    private static readonly int[] TimeScales = [1, 10, 100, 1000];

    private static readonly double[] Windows = [0, 0.01, 0.1, 0.5, 1, 2, 3, 5, 10, 20, 30];

    public MainWindow()
    {
        InitializeComponent();
        Panel.Overlay = Overlay;
        Panel.Changing += PushUndo;
        Panel.Changed += OnChanged;
        Panel.Pushed += OnPushed;
        Panel.Message += m => MessageText.Text = m;
        Panel.Probe += n => hoverName = n;
        Panel.SelectionChanged += () =>
        {
            if (Panel.Selected is { } s)
                addressName = s;
        };
        Rack.Editor = Panel;
        Rack.Changing += PushUndo;
        Rack.Changed += OnChanged;
        Rack.Message += m => MessageText.Text = m;
        Rack.Probe += n => hoverName = n;
        Rack.Address += n => addressName = n;

        foreach (var ch in new[] { "A", "B", "C", "D" })
        {
            XBox.Items.Add(ch);
            YBox.Items.Add(ch);
        }
        foreach (var w in Windows)
            WindowBox.Items.Add(w == 0 ? "= OP" : ScopeView.TimeText(w));
        foreach (int f in TimeScales)
            TimeScaleBox.Items.Add("×" + f.ToString(CultureInfo.InvariantCulture));
        TimeScaleBox.SelectionChanged += TimeScale_Changed;
        WindowBox.SelectionChanged += ScopeBox_Changed;
        SetView(rack: false);

        BuildPalette();
        BuildLibrary();
        foreach (var ex in ExampleLibrary.All)
        {
            var item = new MenuItem { Header = ex.Title.Replace("_", "__") };
            item.Click += (_, _) =>
            {
                if (!ConfirmDiscard())
                    return;
                Load(ex.Build(), null, start: true);
                // an example for one board: SIM becomes that machine (a board keeps its own)
                if (ex.Board is { } needs && board is null)
                    UseProfile(needs);
            };
            ExamplesMenu.Items.Add(item);
        }

        Load(new PanelDocument { Title = "New patch", Rack = RackPlan.Starter() }, null, start: false);
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        PreviewKeyDown += Window_PreviewKeyDown;
    }

    // ---- document -----------------------------------------------------------------------------

    private void Load(PanelDocument d, string? file, bool start)
    {
        loading = true;
        // every element on a module of the rack; a file without a rack gets one made for it (design 6.9)
        d.Profile = doc.Profile;      // the machine stays: SIM's choice or the board's (design 4.12)
        RackPlan.Complete(d);
        doc = d;
        path = file;
        dirty = false;
        undo.Clear();
        redo.Clear();
        Panel.Document = doc;
        Rack.Document = doc;
        Rack.Addressed = null;
        addressName = null;
        Scope.Settings = doc.Scope;
        TitleBox.Text = doc.Title;
        DescriptionBox.Text = doc.Description;
        IcBox.Text = (doc.Run.IcSeconds * 1000).ToString("0.###", CultureInfo.InvariantCulture);
        OpBox.Text = doc.Run.OpSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        HaltBox.IsChecked = doc.Run.HaltOnOverload;
        TimeScaleBox.SelectedIndex = Math.Max(0, Array.IndexOf(TimeScales, doc.Run.TimeScale));
        ShowScopeSettings();
        loading = false;
        Each(m => m.Apply(doc));
        if (start && doc.Run.Mode == RunMode.Repetitive)
            Each(m => m.Repetitive(doc.Run));
        else if (start && doc.Run.Mode == RunMode.Single)
            Each(m => m.Single(doc.Run));
        else
            Each(m => m.IC());
        UpdateTitle();
        UpdatePalette();
        UpdateEquations();
        scalingText = null;
        Panel.Highlight(null, [], []);
        MessageText.Text = file is null ? doc.Title : $"opened {Path.GetFileName(file)}";
        Dispatcher.InvokeAsync(ZoomToFit, DispatcherPriority.Loaded);
    }

    /// <summary>A patch larger than the panel is shown smaller (never larger than 100 %); the rack as a whole.</summary>
    private void ZoomToFit()
    {
        if (rackView)
        {
            var size = Rack.Layout.Size;
            double rw = RackScroll.ViewportWidth, rh = RackScroll.ViewportHeight;
            if (rw <= 0 || rh <= 0)
                return;
            RackZoom.ScaleX = RackZoom.ScaleY = Math.Max(0.3, Math.Min(1, Math.Min(rw / size.Width, rh / size.Height)));
            RackScroll.ScrollToHome();
            return;
        }
        var extent = Panel.Extent();
        double w = PanelScroll.ViewportWidth, h = PanelScroll.ViewportHeight;
        if (w <= 0 || h <= 0)
            return;
        double z = Math.Min(1, Math.Min(w / extent.Width, h / extent.Height));
        Zoom.ScaleX = Zoom.ScaleY = Math.Max(0.5, z);
        PanelScroll.ScrollToHome();
    }

    // ---- two views of one patch ----------------------------------------------------------------

    private bool rackView;
    private string? hoverName;
    private string? addressName;

    /// <summary>The patch editor with the classic symbols, or the machine as a rack of modules (design 6.8).</summary>
    private void SetView(bool rack)
    {
        rackView = rack;
        PanelScroll.Visibility = rack ? Visibility.Collapsed : Visibility.Visible;
        RackScroll.Visibility = rack ? Visibility.Visible : Visibility.Collapsed;
        // the drawer: the editor's elements, or the rack's library of modules
        PalettePanel.Visibility = rack ? Visibility.Collapsed : Visibility.Visible;
        LibraryPanel.Visibility = rack ? Visibility.Visible : Visibility.Collapsed;
        DrawerCaption.Text = rack ? "LIBRARY" : "MODULES";
        DrawerHelp.Text = rack
            ? "Click a module, then click on a row of the rack (Shift keeps placing, Esc stops). Drag a module's plate to move it; right click on it to remove it. Drag from jack to jack to plug a cable; double click pulls it. The wheel turns a dial."
            : EditorHelp;
        Panel.Placing = null;
        Rack.Placing = null;
        PatchKey.IsChecked = !rack;
        RackKey.IsChecked = rack;
        PatchViewItem.IsChecked = !rack;
        RackViewItem.IsChecked = rack;
        // the rack's front panel in the warm grey of the machine, the editor's in the instrument's cool grey
        FrontBar.Background = rack
            ? new LinearGradientBrush(Color.FromRgb(0xE6, 0xE2, 0xD6), Color.FromRgb(0xC2, 0xBC, 0xAB), 90)
            : new LinearGradientBrush(Color.FromRgb(0xED, 0xF0, 0xF2), Color.FromRgb(0xCB, 0xD2, 0xD8), 90);
        hoverName = null;
        if (rack)
        {
            Rack.Addressed = addressName;
            Rack.Rebuild();
        }
        Panel.InvalidateVisual();
        Dispatcher.InvokeAsync(ZoomToFit, DispatcherPriority.Loaded);
        MessageText.Text = rack
            ? "rack: drag from jack to jack to plug a cable; double click pulls it; click a weight tag for 1 or 10; wheel on a dial turns it"
            : "patch editor";
    }

    private void PatchView_Click(object sender, RoutedEventArgs e) => SetView(rack: false);
    private void RackView_Click(object sender, RoutedEventArgs e) => SetView(rack: true);

    private void ShowScopeSettings()
    {
        DisplayBox.SelectedIndex = doc.Scope.Display == ScopeDisplay.XY ? 1 : 0;
        XBox.SelectedIndex = doc.Scope.XChannel;
        YBox.SelectedIndex = doc.Scope.YChannel;
        int wi = Array.FindIndex(Windows, w => Math.Abs(w - doc.Scope.Window) < 1e-9);
        if (wi < 0)
        {
            wi = Array.FindIndex(Windows, w => w > 0 && w >= doc.Scope.Window);
            if (wi < 0)
                wi = Windows.Length - 1;
            doc.Scope.Window = Windows[wi];
        }
        WindowBox.SelectedIndex = wi;
    }

    private void PushUndo()
    {
        undo.Push(PanelFile.Serialize(doc));
        redo.Clear();
        if (undo.Count > 200)
        {
            var keep = undo.Take(200).Reverse().ToArray();
            undo.Clear();
            foreach (var s in keep)
                undo.Push(s);
        }
    }

    /// <summary>The machine the patch runs on (design 4.12): its size in the palette and the rack, its frames.
    /// Not an undo step: the patch itself does not change.</summary>
    public void UseProfile(BoardProfile profile)
    {
        if (doc.Profile == profile)
            return;
        doc.Profile = profile;
        Each(m => m.Apply(doc));
        UpdatePalette();
        Rack.Rebuild();
        Panel.InvalidateVisual();
        MessageText.Text = $"{profile.Name}: {profile.Capacity.Integrators} integrators, {profile.Capacity.Summers} summers, " +
                           $"frames of {string.Join(", ", profile.FrameChoices.Select(h => $"{h * 1e6:0}"))} µs";
    }

    /// <summary>A button pressed or released (design 6.11): the machine takes it, the patch is unchanged.</summary>
    private void OnPushed()
    {
        Each(m => m.Apply(doc));
        Rack.Rebuild();
        Panel.InvalidateVisual();
    }

    private void OnChanged()
    {
        dirty = true;
        Each(m => m.Apply(doc));
        UpdateTitle();
        UpdatePalette();
        UpdateEquations();
        // a change in one view shows in the other
        Rack.Rebuild();
        Panel.InvalidateMeasure();
        Panel.InvalidateVisual();
    }

    // ---- global time scale, equations, scaling help -------------------------------------------

    private void TimeScale_Changed(object? sender, EventArgs e)
    {
        if (loading || TimeScaleBox.SelectedIndex < 0)
            return;
        int f = TimeScales[TimeScaleBox.SelectedIndex];
        if (f == doc.Run.TimeScale)
            return;
        PushUndo();
        doc.Run.TimeScale = f;
        OnChanged();
        Panel.InvalidateVisual();
        MessageText.Text = $"time scale ×{f}: every integrator {f} times faster";
    }

    private void UpdateEquations() => EquationsBox.Text = Equations.Text(doc);

    private void InfoTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != InfoTabs)
            return;
        if (InfoTabs.SelectedItem == ScalingTab)
        {
            scalingText = null;
            UpdateScaling();
        }
        else
        {
            Panel.Highlight(null, [], []);
        }
    }

    private string? scalingText;
    private DateTime scalingTime;
    private IReadOnlyList<Scaling.Advice> advice = [];

    /// <summary>The scaling help from the newest run's peaks; rebuilt only when the advice changes.</summary>
    private void UpdateScaling()
    {
        var s = Machine.Latest;
        if (s is null)
        {
            ScalingHeader.Text = "Run the patch (REP or Single) to measure the peaks.";
            return;
        }
        // REP: the last complete run (the peaks of the current one start again with every run)
        var list = s.LastRun is { } r
            ? Scaling.Analyze(doc, n => r.Has(n) ? r.PeakOf(n) : null, r.Overloaded)
            : Scaling.Analyze(doc, n => s.Has(n) ? s.PeakOf(n) : null, s.Overloaded);
        string text = string.Join("\n", list.Select(a => a.Title + string.Concat(a.Inputs.Select(c => c.Text)) + string.Concat(a.Outputs.Select(c => c.Text))));
        if (text == scalingText)
            return;
        scalingText = text;
        advice = list;
        string? keep = (ScalingList.SelectedItem as FrameworkElement)?.Tag as string;
        ScalingList.Items.Clear();
        string which = s.LastRun is not null ? "the last complete run" : string.Create(CultureInfo.InvariantCulture, $"this run so far (t = {s.RunTime:0.00} s)");
        ScalingHeader.Text = list.Count == 0
            ? string.Create(CultureInfo.InvariantCulture, $"Peaks of {which} between {Scaling.Low:0.0} and {Scaling.High:0.0} MU everywhere: the patch is well scaled.")
            : $"Peaks of {which}. Select an entry: purple cords × c, teal cords × 1/c, so the rest of the patch stays the same.";
        foreach (var a in list)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 3, 0, 5), Tag = a.Element };
            var brush = a.Level switch
            {
                Scaling.Level.Overload => Brushes.Firebrick,
                Scaling.Level.High => Brushes.DarkOrange,
                _ => Brushes.SlateGray,
            };
            panel.Children.Add(new TextBlock { Text = a.Title, FontWeight = FontWeights.SemiBold, Foreground = brush, TextWrapping = TextWrapping.Wrap });
            if (a.Inputs.Count > 0)
                panel.Children.Add(Lines($"into {a.Element}, × {a.Factor.ToString("0.##", CultureInfo.InvariantCulture)}:", a.Inputs, "#7B3FE4"));
            if (a.Outputs.Count > 0)
                panel.Children.Add(Lines($"from {a.Element}, × 1/{a.Factor.ToString("0.##", CultureInfo.InvariantCulture)}:", a.Outputs, "#009C9C"));
            if (a.Note is { } note)
                panel.Children.Add(new TextBlock { Text = note, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 2, 0, 0) });
            ScalingList.Items.Add(panel);
            if (a.Element == keep)
                ScalingList.SelectedItem = panel;
        }
        if (ScalingList.SelectedItem is null)
            Panel.Highlight(null, [], []);
    }

    private static TextBlock Lines(string head, IReadOnlyList<Scaling.Change> changes, string color)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 2, 0, 0) };
        t.Inlines.Add(new System.Windows.Documents.Run(head) { Foreground = PanelPalette.Frozen(color), FontWeight = FontWeights.SemiBold });
        foreach (var c in changes)
            t.Inlines.Add(new System.Windows.Documents.Run("\n  " + c.Text));
        return t;
    }

    private void ScalingList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if ((ScalingList.SelectedItem as FrameworkElement)?.Tag is string name && advice.FirstOrDefault(a => a.Element == name) is { } a)
            Panel.Highlight(name, a.Inputs.Select(c => c.Wire), a.Outputs.Select(c => c.Wire));
        else
            Panel.Highlight(null, [], []);
    }

    private void Restore(string json)
    {
        var d = PanelFile.Parse(json);
        doc.Elements = d.Elements;
        doc.Wires = d.Wires;
        doc.Scope = d.Scope;
        doc.Run = d.Run;
        doc.Rack = d.Rack;
        Panel.Document = doc;
        Rack.Document = doc;
        Scope.Settings = doc.Scope;
        loading = true;
        ShowScopeSettings();
        TimeScaleBox.SelectedIndex = Math.Max(0, Array.IndexOf(TimeScales, doc.Run.TimeScale));
        loading = false;
        scalingText = null;
        Panel.Highlight(null, [], []);
        OnChanged();
    }

    private void UpdateTitle() =>
        Title = $"{(path is null ? doc.Title : Path.GetFileNameWithoutExtension(path))}{(dirty ? " *" : "")} – FANACOM";

    /// <summary>Forgets that the patch changed (the self-test closes without asking).</summary>
    public void DiscardChanges() => dirty = false;

    private bool ConfirmDiscard()
    {
        if (!dirty)
            return true;
        var r = MessageBox.Show(this, "The patch has changed. Save it first?", "FANACOM",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r switch
        {
            MessageBoxResult.Yes => Save(saveAs: false),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private bool Save(bool saveAs)
    {
        if (saveAs || path is null)
        {
            var dlg = new SaveFileDialog
            {
                Filter = $"Analog computer patch (*{PanelFile.Extension})|*{PanelFile.Extension}",
                FileName = SafeName(doc.Title) + PanelFile.Extension,
            };
            if (dlg.ShowDialog(this) != true)
                return false;
            path = dlg.FileName;
        }
        try
        {
            PanelFile.Save(doc, path);
            dirty = false;
            UpdateTitle();
            MessageText.Text = $"saved {Path.GetFileName(path)}";
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private static string SafeName(string s)
    {
        var name = new string([.. s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)]).Trim();
        return name.Length == 0 ? "patch" : name;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!ConfirmDiscard())
            e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        timer.Stop();
        board?.Dispose();
        sim.Dispose();
        base.OnClosed(e);
    }

    // ---- palette ------------------------------------------------------------------------------

    private void BuildPalette()
    {
        void Add(ElementType type, int sign, string title)
        {
            var b = new Button { Style = (Style)FindResource("PaletteButton"), Tag = title };
            b.Click += (_, _) =>
            {
                Panel.Placing = type;
                placingSign = sign;
                Panel.Focus();
                MessageText.Text = $"click on the panel to place: {title.ToLowerInvariant()}";
            };
            PalettePanel.Children.Add(b);
            paletteButtons.Add((b, type, sign));
        }
        Add(ElementType.Integrator, 0, "Integrator");
        Add(ElementType.Summer, 0, "Summer / inverter");
        Add(ElementType.Potentiometer, 0, "Potentiometer");
        Add(ElementType.Multiplier, 0, "Multiplier");
        Add(ElementType.Function, 0, "Function generator");
        Add(ElementType.Comparator, 0, "Comparator");
        Add(ElementType.Reference, 1, "Reference +1");
        Add(ElementType.Reference, -1, "Reference −1");
        Add(ElementType.Input, 0, "Analog input");
        Add(ElementType.Generator, 0, "Signal generator");
        Add(ElementType.Switch, 0, "Switch");
        Add(ElementType.Button, 0, "Button");
        Add(ElementType.Led, 0, "RGB LED");
        Add(ElementType.Lamp, 0, "LED");
        Add(ElementType.Accel, 0, "Acceleration");
        // a new reference takes the sign of the palette button it came from
        Panel.Placed = e =>
        {
            if (e.Kind == ElementKind.Reference && placingSign != 0)
                e.Setting = placingSign;
        };
    }

    private int placingSign;

    private const string EditorHelp = "Click a module, then click on the panel (Shift keeps placing). Drag from an output to an input to plug a cord. Mouse wheel turns a potentiometer (Shift: fine), double click types a value. Right click for weights, time scale, scope channel and another number (A5, LD5 ...); 1 to 4 puts the selected element on a channel. R turns the selected symbol (Shift+R back); drag a cord's segment to move it.";

    private readonly List<(Button Button, RackModuleType Type)> libraryButtons = [];

    /// <summary>The rack's library (design 6.9): a module picked here is placed with the next click on a row.</summary>
    private void BuildLibrary()
    {
        foreach (var type in RackModuleType.Library)
        {
            var b = new Button { Style = (Style)FindResource("PaletteButton"), Height = 30 };
            b.Click += (_, _) =>
            {
                Rack.Placing = type;
                MessageText.Text = $"click on a row of the rack to place: {type.Title.ToLowerInvariant()} ({type.Width} unit{(type.Width == 1 ? "" : "s")})";
            };
            LibraryPanel.Children.Add(b);
            libraryButtons.Add((b, type));
        }
    }

    private void UpdateLibrary()
    {
        foreach (var (button, type) in libraryButtons)
        {
            int left = RackPlan.Left(doc, type);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = type.Title, Foreground = Brushes.Black });
            var count = new TextBlock
            {
                Text = left == int.MaxValue ? "" : $"{left} left",
                Foreground = left == 0 ? Brushes.Firebrick : Brushes.SlateGray,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(count, 1);
            grid.Children.Add(count);
            button.Content = grid;
            button.IsEnabled = left > 0;
            button.ToolTip = $"{type.Title}: {type.Width} unit{(type.Width == 1 ? "" : "s")} wide" +
                (left == int.MaxValue ? "" : $"; {left} of the machine's {ElementType.Of(type.Kind).Count(doc.Capacity)} not on the rack yet");
        }
    }

    private void UpdatePalette()
    {
        UpdateLibrary();
        foreach (var (button, type, _) in paletteButtons)
        {
            int free = doc.Free(type);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = (string)button.Tag, Foreground = Brushes.Black });
            var count = new TextBlock
            {
                Text = free == int.MaxValue ? "" : $"{free} of {type.Count(doc.Capacity)}",
                Foreground = free == 0 ? Brushes.Firebrick : Brushes.SlateGray,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(count, 1);
            grid.Children.Add(count);
            button.Content = grid;
            button.IsEnabled = free > 0;
            button.ToolTip = free == int.MaxValue ? null : $"{free} of {type.Count(doc.Capacity)} free";
            // a kind this machine does not have (the Arty's switches on the MAX1000) is not offered
            button.Visibility = type.Count(doc.Capacity) == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // ---- live display -------------------------------------------------------------------------

    private Table? frameTable;

    private string FrameText(Table t) =>
        $"{t.Formats.FrameSeconds * 1e6:0} µs frame · {doc.Profile.FrameClocks(t)} of {doc.Profile.PeriodClocks(t)} clocks";

    private string SimName => doc.Profile == BoardProfile.ArtyZ7 ? "SIM" : $"SIM {doc.Profile.Name}";

    private static string RateText(Table? t) => t is null || t.Formats.FrameRate >= 1e6 ? "1 MHz" : $"{t.Formats.FrameRate / 1e3:0} kHz";

    private void Refresh()
    {
        if (board is { Lost: true } lost)
        {
            // the board stopped answering: back to SIM, which has every change
            board = null;
            lost.Dispose();
            boardFault = $"{lost.Name}: {lost.Fault} – back to SIM";
        }
        Panel.BoardKeys = board?.BoardSupport == true;      // the board's switches and buttons are its own
        var s = Machine.Latest;
        Panel.Snapshot = s;
        Rack.Snapshot = s;
        Scope.Snapshot = s;
        var table = Machine.Table;
        if (table != frameTable)
        {
            // the engine's frame for this patch (design D8): 1 µs when its clocks fit, else 2 µs
            frameTable = table;
            TermsText.Text = table is null ? "" : FrameText(table);
            TermsText.ToolTip = table is null ? null :
                $"{table.Terms.Length} input terms; the {doc.Profile.Name}'s engine needs {doc.Profile.FrameClocks(table)} of its clocks a frame, " +
                $"{doc.Profile.PeriodClocks(table)} fit the {table.Formats.FrameSeconds * 1e6:0} µs frame";
        }
        ErrorText.Text = Machine.Error ?? (Machine.Fault is { } f ? $"{Machine.Name}: {f}" : boardFault ?? "");
        // the voltmeter: what the mouse points at, else the selected or addressed element
        string? probe = hoverName ?? addressName;
        if (probe is not null && doc.Find(probe) is null)
            probe = addressName = null;
        // a named parameter shows its value in its own units (design 6.10)
        if (probe is not null && doc[probe] is { } pe && Parameter.HasRange(pe))
        {
            DvmCaption.Text = $"DVM · {probe} {pe.Label}{(string.IsNullOrWhiteSpace(pe.Unit) ? "" : $" [{pe.Unit}]")}";
            Dvm.Text = NixieDisplay.FormatValue(Parameter.Value(pe));
        }
        else
        {
            DvmCaption.Text = probe is null ? "DVM" : $"DVM · {probe}";
            Dvm.Text = NixieDisplay.Format(probe is null ? null : Panel.ValueOf(probe));
        }
        if (s is null)
            return;
        OverloadLamp.IsLit = s.Overload.Any(o => o);
        RunLamp.IsLit = s.Mode == Mode.OP;
        string mode = s.RunMode switch
        {
            RunMode.Repetitive => $"REP · {s.Mode}",
            RunMode.Single => s.Mode == Mode.HOLD ? "Single · done" : $"Single · {s.Mode}",
            _ => s.Mode.ToString(),
        };
        ModeText.Text = mode;
        MachineText.Text = board is not null
            ? $"{board.Name} · {RateText(table)} · real time"
            : s.Speed >= 0.98
            ? $"{SimName} · {RateText(table)} · real time"
            : string.Create(CultureInfo.InvariantCulture, $"{SimName} · {s.Speed:0.00}× real time");
        MachineText.ToolTip = board is not null
            ? $"The FPGA engine on the board, firmware {board.Info?.FirmwareText}, engine clock {board.Info?.ClockHz / 1e6:0} MHz" +
              (board.OutsideWorld
                  ? "\nAnalog inputs A0..A8 from the board's analog pins (A0..A5: 1.65 V = 0, 0..3.3 V = -1..+1)," +
                    "\nscope channels A..D as voltages on IO0..IO3 (1.65 V = 0, 1.32 V per unit), comparators C1..C4 on IO4..IO7"
                  : "") +
              (board.BoardSupport ? "\nthe board's switches SW0, SW1, buttons BTN0..BTN3 and RGB LEDs LD4, LD5" : "") +
              (board.Streaming ? $"\nscope: the stream, {board.StreamSamples:N0} samples, {board.StreamLost:N0} lost" : "")
            : s.Speed >= 0.98 ? null : "the PC is too slow for real time";
        TimeText.Text = string.Create(CultureInfo.InvariantCulture, $"t = {s.RunTime:0.000} s");
        IcButton.IsChecked = s.RunMode == RunMode.Manual && s.Mode == Mode.IC;
        OpButton.IsChecked = s.RunMode == RunMode.Manual && s.Mode == Mode.OP;
        HoldButton.IsChecked = s.RunMode == RunMode.Manual && s.Mode == Mode.HOLD;
        RepButton.IsChecked = s.RunMode == RunMode.Repetitive;
        SingleButton.IsChecked = s.RunMode == RunMode.Single;
        if (InfoTabs.SelectedItem == ScalingTab && (DateTime.Now - scalingTime).TotalSeconds >= 0.5)
        {
            scalingTime = DateTime.Now;
            UpdateScaling();
        }
    }

    // ---- machine: SIM or the board ------------------------------------------------------------

    private string? boardFault;
    private bool connecting;

    private void MachineMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != MachineMenu)
            return;
        MachineMenu.Items.Clear();
        // SIM computes as either board's machine: its size and frames, bit for bit (design 4.12)
        foreach (var (profile, key, what) in new[] { (BoardProfile.ArtyZ7, "_SIM", "the full machine"), (BoardProfile.Max1000, "S_IM", "the small machine") })
        {
            var simItem = new MenuItem { Header = $"{key} as {profile.Name} – {what} on this PC", IsCheckable = true, IsChecked = board is null && doc.Profile == profile };
            simItem.Click += (_, _) =>
            {
                Disconnect();
                UseProfile(profile);
            };
            MachineMenu.Items.Add(simItem);
        }
        MachineMenu.Items.Add(new Separator());
        var ports = System.IO.Ports.SerialPort.GetPortNames()
            .Distinct()
            .OrderBy(p => int.TryParse(new string([.. p.Where(char.IsDigit)]), out int n) ? n : int.MaxValue)
            .ToArray();
        if (ports.Length == 0)
            MachineMenu.Items.Add(new MenuItem { Header = "no serial port", IsEnabled = false });
        foreach (var port in ports)
        {
            var item = new MenuItem { Header = $"_Board on {port}", IsCheckable = true, IsChecked = board?.Port == port, IsEnabled = !connecting };
            item.Click += (_, _) => Connect(port);
            MachineMenu.Items.Add(item);
        }
        // the startup patch (design 4.11): what the board computes at power-up, without a PC
        MachineMenu.Items.Add(new Separator());
        bool canStore = board?.Info is { CanStorePatch: true };
        var store = new MenuItem { Header = "S_tore this patch on the board (runs at power-up)", IsEnabled = canStore };
        store.Click += (_, _) => StoreStartupPatch();
        MachineMenu.Items.Add(store);
        var clear = new MenuItem { Header = "C_lear the board's startup patch", IsEnabled = canStore };
        clear.Click += (_, _) => ClearStartupPatch();
        MachineMenu.Items.Add(clear);
    }

    private async void StoreStartupPatch()
    {
        if (board is not { } b)
            return;
        boardFault = "storing the patch in the board's flash …";
        try
        {
            string what = await b.StoreStartupPatchAsync(doc);
            var info = await b.ReadStartupPatchInfoAsync();
            boardFault = null;
            MessageBox.Show(this,
                $"Stored in the board's flash: at power-up the board loads \"{doc.Title}\" and runs it ({what}), " +
                $"with or without a PC.\n\n{info.Length / 10:N0} engine writes, CRC-32 {info.Crc:X8}. Potentiometers and scope " +
                "channels (the outputs IO0..IO3) as they are now; a change later needs storing again.",
                "FANACOM", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            boardFault = null;
            MessageBox.Show(this, $"The patch was not stored: {ex.Message}", "FANACOM", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ClearStartupPatch()
    {
        if (board is not { } b)
            return;
        try
        {
            await b.ClearStartupPatchAsync();
            MessageBox.Show(this, "The board's startup patch is cleared: at power-up the engine waits in IC with nothing loaded.",
                "FANACOM", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"The startup patch was not cleared: {ex.Message}", "FANACOM", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Connect(string port)
    {
        if (connecting || board?.Port == port)
            return;
        Disconnect();
        connecting = true;
        boardFault = $"connecting to the board on {port} …";
        try
        {
            var b = await Task.Run(() => Board.Open(port));
            boardFault = null;
            UseProfile(b.Profile);         // the board says which it is (design 4.12): palette, rack and frames follow
            board = b;
            // the board takes the panel and the SIM's run mode
            b.Apply(doc);
            var s = sim.Latest;
            switch (s?.RunMode)
            {
                case RunMode.Repetitive:
                    b.Repetitive(doc.Run);
                    break;
                case RunMode.Single:
                    b.Single(doc.Run);
                    break;
                default:
                    b.IC();
                    if (s?.Mode == Mode.OP)
                        b.OP();
                    break;
            }
        }
        catch (Exception ex)
        {
            boardFault = null;
            MessageBox.Show(this,
                $"The board on {port} does not answer: {ex.Message}\n\nIs FANACOM running on it? The Arty Z7-20 starts " +
                "it from its flash at power-up (jumper JP4 on QSPI), the MAX1000 from its configuration flash; or load it " +
                "over JTAG (see the manual) and try again.",
                "FANACOM", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            connecting = false;
        }
    }

    private void Disconnect()
    {
        if (board is null)
            return;
        var b = board;
        board = null;
        boardFault = null;
        b.Dispose();
    }
    // ---- run control --------------------------------------------------------------------------

    private void ReadRunBoxes()
    {
        if (double.TryParse(IcBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ic) && ic > 0)
            doc.Run.IcSeconds = Math.Clamp(ic / 1000, 1e-6, 10);
        if (double.TryParse(OpBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double op) && op > 0)
            doc.Run.OpSeconds = Math.Clamp(op, 1e-5, 1000);
        IcBox.Text = (doc.Run.IcSeconds * 1000).ToString("0.###", CultureInfo.InvariantCulture);
        OpBox.Text = doc.Run.OpSeconds.ToString("0.#####", CultureInfo.InvariantCulture);
    }

    private void Ic_Click(object sender, RoutedEventArgs e) { doc.Run.Mode = RunMode.Manual; Each(m => m.IC()); }
    private void Op_Click(object sender, RoutedEventArgs e) { doc.Run.Mode = RunMode.Manual; Each(m => m.OP()); }
    private void Hold_Click(object sender, RoutedEventArgs e) { doc.Run.Mode = RunMode.Manual; Each(m => m.Hold()); }

    private void Rep_Click(object sender, RoutedEventArgs e)
    {
        ReadRunBoxes();
        doc.Run.Mode = RunMode.Repetitive;
        Each(m => m.Repetitive(doc.Run));
    }

    private void Single_Click(object sender, RoutedEventArgs e)
    {
        ReadRunBoxes();
        doc.Run.Mode = RunMode.Single;
        Each(m => m.Single(doc.Run));
    }

    private void RunBox_LostFocus(object sender, RoutedEventArgs e)
    {
        double ic = doc.Run.IcSeconds, op = doc.Run.OpSeconds;
        ReadRunBoxes();
        if (ic == doc.Run.IcSeconds && op == doc.Run.OpSeconds)
            return;
        dirty = true;
        UpdateTitle();
        Each(m => m.Apply(doc));     // the time base may be the OP time
        // a running sequence takes the new times at once
        if (Machine.Latest?.RunMode == RunMode.Repetitive)
            Each(m => m.Repetitive(doc.Run));
    }

    private void RunBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            RunBox_LostFocus(sender, e);
    }

    private void Halt_Click(object sender, RoutedEventArgs e)
    {
        doc.Run.HaltOnOverload = HaltBox.IsChecked == true;
        dirty = true;
        Each(m => m.Apply(doc));
    }

    private void ScopeBox_Changed(object? sender, EventArgs e)
    {
        if (loading || DisplayBox.SelectedIndex < 0)
            return;
        doc.Scope.Display = DisplayBox.SelectedIndex == 1 ? ScopeDisplay.XY : ScopeDisplay.Time;
        doc.Scope.XChannel = Math.Max(0, XBox.SelectedIndex);
        doc.Scope.YChannel = Math.Max(0, YBox.SelectedIndex);
        if (WindowBox.SelectedIndex >= 0)
            doc.Scope.Window = Windows[WindowBox.SelectedIndex];
        Scope.Settings = doc.Scope;
        Scope.InvalidateVisual();
        dirty = true;
        UpdateTitle();
        Each(m => m.Apply(doc));
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (loading)
            return;
        doc.Title = TitleBox.Text;
        dirty = true;
        UpdateTitle();
    }

    private void DescriptionBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (loading)
            return;
        doc.Description = DescriptionBox.Text;
        dirty = true;
        UpdateTitle();
    }

    // ---- menus and keys -----------------------------------------------------------------------

    private void New_Click(object sender, RoutedEventArgs e)
    {
        // a new patch starts from the rack of the one that was open, with nothing in use
        if (ConfirmDiscard())
            Load(new PanelDocument { Title = "New patch", Rack = RackPlan.Reuse(doc.Rack) }, null, start: false);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard())
            return;
        var dlg = new OpenFileDialog { Filter = $"Analog computer patch (*{PanelFile.Extension})|*{PanelFile.Extension}|All files|*.*" };
        if (dlg.ShowDialog(this) != true)
            return;
        try
        {
            Load(PanelFile.Load(dlg.FileName), dlg.FileName, start: true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Open", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save(saveAs: false);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => Save(saveAs: true);
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (undo.Count == 0)
            return;
        redo.Push(PanelFile.Serialize(doc));
        Restore(undo.Pop());
        MessageText.Text = "undone";
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (redo.Count == 0)
            return;
        undo.Push(PanelFile.Serialize(doc));
        Restore(redo.Pop());
        MessageText.Text = "redone";
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => Panel.DeleteSelection();

    private void Peaks_Click(object sender, RoutedEventArgs e)
    {
        Panel.ShowPeaks = PeaksItem.IsChecked;
        Panel.InvalidateVisual();
    }

    private void Dark_Click(object sender, RoutedEventArgs e)
    {
        Panel.Palette = DarkItem.IsChecked ? PanelPalette.Dark : PanelPalette.Light;
        Paper.Palette = Panel.Palette;
        PanelScroll.Background = Panel.Palette.Background;
    }

    private ScaleTransform CurrentZoom => rackView ? RackZoom : Zoom;

    private void SetZoom(double z)
    {
        z = Math.Clamp(z, rackView ? 0.3 : 0.4, 2.5);
        CurrentZoom.ScaleX = CurrentZoom.ScaleY = z;
        MessageText.Text = $"zoom {z * 100:0} %";
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(CurrentZoom.ScaleX * 1.15);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(CurrentZoom.ScaleX / 1.15);
    private void Zoom100_Click(object sender, RoutedEventArgs e) => SetZoom(1);
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => ZoomToFit();

    private void PanelScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;
        SetZoom(CurrentZoom.ScaleX * (e.Delta > 0 ? 1.1 : 1 / 1.1));
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool inText = Keyboard.FocusedElement is TextBox;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && !inText)
        {
            switch (e.Key)
            {
                case Key.Z: Undo_Click(this, e); e.Handled = true; return;
                case Key.Y: Redo_Click(this, e); e.Handled = true; return;
            }
        }
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.N: New_Click(this, e); e.Handled = true; return;
                case Key.O: Open_Click(this, e); e.Handled = true; return;
                case Key.S: Save_Click(this, e); e.Handled = true; return;
            }
        }
        switch (e.Key)
        {
            case Key.F1: Manual_Click(this, e); e.Handled = true; break;
            case Key.F2: ElementHelp(); e.Handled = true; break;
            case Key.F5: Op_Click(this, e); e.Handled = true; break;
            case Key.F6: Rep_Click(this, e); e.Handled = true; break;
            case Key.F7: Hold_Click(this, e); e.Handled = true; break;
            case Key.F8: Ic_Click(this, e); e.Handled = true; break;
            case Key.F9: SetView(rack: false); e.Handled = true; break;
            case Key.F10: SetView(rack: true); e.Handled = true; break;
            case Key.System when e.SystemKey == Key.F10: SetView(rack: true); e.Handled = true; break;
        }
    }

    /// <summary>F2: what the selected element does, in the classic terms.</summary>
    private void ElementHelp()
    {
        if (Panel.Selected is not { } name || doc.Find(name) is not { } el)
        {
            MessageText.Text = "select an element, then F2";
            return;
        }
        string text = el.Kind switch
        {
            ElementKind.Integrator =>
                "y = −(IC + k0·∫ Σ wᵢ·xᵢ dt)\n\nInverting integrator with four inputs (weight 1 or 10, right click on the jack) and an IC jack on top. " +
                "In IC the output is −IC; in OP it integrates; in HOLD it keeps its value. The time scale k0 (1, 10, 100, 1000; right click) " +
                "makes it faster: with k0 = 10 an input of 0.1 changes the output by 1 machine unit per second.",
            ElementKind.Summer =>
                "y = −Σ wᵢ·xᵢ\n\nInverting summer with four inputs (weight 1 or 10). With one input of weight 1 it is an inverter: " +
                "the classic machine has no other way to change a sign.",
            ElementKind.Potentiometer =>
                "y = a·x, 0 ≤ a ≤ 1\n\nCoefficient potentiometer. Mouse wheel ±0.01, Shift + wheel ±0.001, double click to type. " +
                "On the machine it costs nothing: its setting is folded into the coefficient of the input it feeds. " +
                "Larger coefficients come from weight 10, negative ones from an inverter.\n\n" +
                "Right click → Parameter… gives it a name, a unit and a range: at full scale its dial then covers 0 … maximum " +
                "(a = value / maximum) and shows the value in the parameter's units.",
            ElementKind.Multiplier =>
                "y = x1·x2\n\nFour-quadrant multiplier, not inverting. Machine units: 0.5 × 0.5 = 0.25. Scale products so they stay within ±1.",
            ElementKind.Function =>
                $"y = f(x), now {el.Function}\n\nFunction generator: a table of 1025 points over x = −1 … +1, linear interpolation. Right click to choose the function.",
            ElementKind.Comparator =>
                "y = a if c ≥ 0, else b\n\nComparator with an electronic switch. c is the weighted sum of the control jack at the bottom. " +
                "An open jack is 0: with a open, the output is 0 while c ≥ 0. Used for limits, bounces, and switching between equations.",
            ElementKind.Reference =>
                "+1 or −1 machine unit, the reference voltage of the machine (±10 V on a classic one). Double click changes the sign. " +
                "Constants come from a reference through a potentiometer.",
            ElementKind.Input =>
                "An analog input (XADC on the board). In SIM its value is set with the mouse wheel or a double click (−1 … +1).",
            ElementKind.Accel =>
                $"{el.Name} = a_{char.ToLowerInvariant(el.Name[1])} / {doc.Run.AccelFullScale} g\n\nOne axis of the MAX1000's accelerometer (LIS3DH, " +
                "1344 readings per second, 12 bits): the chip's full scale is ±1 MU, so a board lying flat gives AZ = 1 g. " +
                "Right click: the full scale (±2, 4, 8 or 16 g, the same for all three axes). In SIM, and on a board " +
                "image without the accelerometer, its value is set with the mouse wheel or a double click (−1 … +1).",
            ElementKind.Generator =>
                "y = A·wave(2π·f·t): sine, ramp (−A … +A) or square (+A, then −A)\n\nSignal generator, a 48-bit phase counter " +
                "that advances every frame (frequency steps of 3.6 nHz, up to 50 kHz). Mouse wheel: frequency ±1 %, Shift ±0.1 %; " +
                "double click to type it (\"440\", \"2.5k\"). Right click: waveform and amplitude. The phase starts at 0 in IC, " +
                "so every run of REP starts the same way; HOLD stops it.",
            ElementKind.Switch =>
                "+1 when on, otherwise its off value (0 or −1)\n\nOne of the board's slide switches (SW0, SW1). In SIM a click " +
                "flips it; on the board the switch itself decides (debounced, 10 ms). Off value 0 makes it a step into a sum; " +
                "−1 makes it a control for a comparator's c (c ≥ 0 when on). Right click: off value.",
            ElementKind.Button =>
                "+1 while pressed, otherwise its off value (0 or −1)\n\nOne of the board's push buttons (BTN0 … BTN3; on the MAX1000 " +
                "BTN0 is its button USER). In SIM it is " +
                "pressed while the mouse holds it; on the board the button itself (debounced, 10 ms). Right click: off value.",
            ElementKind.Led =>
                "r, g, b: 0 … 1 MU from dark to full\n\nOne of the board's RGB LEDs (LD4, LD5). Each colour shines with the value " +
                "at its input (below 0: dark). In SIM the symbol and the rack glow in the mixed colour; on the board the LED " +
                "itself, at a quarter of its full current. It has no output.",
            ElementKind.Lamp =>
                "in: 0 … 1 MU from dark to full\n\nOne of the MAX1000's LEDs (LED0 … LED7). It shines with the value at its " +
                "input (below 0: dark). In SIM the symbol and the rack glow; on the board the LED itself. It has no output. " +
                "LED0 … LED3 show IC, OP, HOLD and an overload while the patch leaves them free.",
            _ => el.Type.Title,
        };
        MessageBox.Show(this, text, $"{el.Name}  {el.Type.Title}", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>The manual (F1): Manual.pdf beside the program, else the repository's docs folder (a build from source).</summary>
    public static string? FindManual()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        if (File.Exists(Path.Combine(dir.FullName, "Manual.pdf")))
            return Path.Combine(dir.FullName, "Manual.pdf");
        for (; dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "docs", "Manual.pdf")))
                return Path.Combine(dir.FullName, "docs", "Manual.pdf");
        return null;
    }

    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        if (FindManual() is not { } pdf)
        {
            MessageBox.Show(this, "The manual (Manual.pdf) is not beside the program. It is in the release archive and in the docs folder of github.com/andiepp/FANACOM.",
                "Manual", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pdf) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"The manual could not be opened: {ex.Message}\n\n{pdf}", "Manual", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ElementHelp_Click(object sender, RoutedEventArgs e) => ElementHelp();
    private void HowTo_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this,
            "Placing: click an element in the palette, then click on the panel. Shift keeps placing; Esc stops. " +
            "A potentiometer dropped onto a cord goes into it.\n\n" +
            "Number: a new element gets the lowest free number of its kind; right click → Number gives it another free one " +
            "(the analog input A5 without A0 … A4, LD5 instead of LD4), its cords and scope channel go with it.\n\n" +
            "Signal generator: mouse wheel sets the frequency (±1 %, Shift ±0.1 %), double click types it; right click for waveform and amplitude (in the rack also the frequency: steps from 1 Hz to 50 kHz, or Other… to type it).\n\n" +
            "Cords: drag from an output (the dot on the right of a symbol) to an input jack, or the other way round. " +
            "A jack takes one cord; drag a cord out of its jack to move it, or drop it anywhere to pull it. An open jack is 0.\n\n" +
            "Cord paths: drag any segment of a cord sideways to move it; the corners follow. Right click on the cord → Automatic route undoes it.\n\n" +
            "Rotate: R turns the selected symbol 90° clockwise, Shift+R counter-clockwise (also in its right-click menu).\n\n" +
            "Potentiometers: mouse wheel ±0.01, Shift + wheel ±0.001, double click to type the value. Right click → Parameter: name, unit and range (full scale).\n\n" +
            "Right click on a cord or an input jack: weight 1 or 10. Right click on an integrator: time scale k0.\n\n" +
            "Scope: right click → Scope channel, or select an element and press 1 to 4. Hover over a cord or an output for its value.\n\n" +
            "Run: F8 IC, F5 OP, F7 HOLD, F6 REP. The machine runs while you patch; every change is live. " +
            "Time × is the global time scale: a factor on every integrator's k0 (up to 1000 together).\n\n" +
            "Overload: a red lamp on the symbol when |y| > 1 machine unit; outputs are limited at ±1.25. View → Peak values shows the largest value of the run; " +
            "the Scaling tab says which element to rescale, by which factor, and at which cords (selected: highlighted on the panel).\n\n" +
            "Equations tab: the equations of the patch, derived from the cords, to check them against the problem.\n\n" +
            "Rack (F10, F9 back): the same patch as the machine itself, a rack of modules with banana jacks. Drag from a jack to another " +
            "to plug a cable (red collars are outputs, black inputs, yellow IC, coloured the scope channels); an output has three bused jacks, " +
            "more cables stack on them. Drag a cable out of its input to move it, or double click it to pull it. Click a weight tag for 1 or 10, " +
            "the switch of a reference for ±1, a module's name to put it on the voltmeter; the mouse wheel turns a dial. A dimmed module is not " +
            "in use: plugging a cable into it puts it on the patch (and its symbol on the editor).\n\n" +
            "Voltmeter (nixie tubes): the value of whatever the mouse points at, else of the selected or addressed element.\n\n" +
            "Board (Machine menu): the FPGA engine on the Arty Z7 over its USB serial port. In manual OP the scope streams sweeps of 50 ms or more " +
            "without a gap; REP and short sweeps come from the capture. Machine → Store this patch on the board: at power-up the board loads it " +
            "and runs it as it runs now (REP, a single run or OP), without a PC.\n\n" +
            "F2: help on the selected element. F1: the manual.",
            "How to patch", MessageBoxButton.OK, MessageBoxImage.Information);

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var v = typeof(MainWindow).Assembly.GetName().Version;
        MessageBox.Show(this,
            $"FANACOM, the FPGA analog computer: IDE {v?.ToString(3)} (SIM, or the board over its serial port)\n\n" +
            "A digital analog computer for the Digilent Arty Z7-20, patched live. " +
            "SIM is the bit-exact model of the FPGA engine: 1 µs frames (2 µs for a patch that needs more of the engine's clocks), fixed point, semi-implicit integration.\n\n" +
            "Dr. Andreas Eppinger",
            "About", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---- export -------------------------------------------------------------------------------

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (Scope.Newest is not { } sw)
        {
            MessageText.Text = "nothing on the scope yet";
            return;
        }
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = SafeName(doc.Title) + ".csv" };
        if (dlg.ShowDialog(this) != true)
            return;
        var sb = new StringBuilder("t_s");
        for (int ch = 0; ch < 4; ch++)
            if (sw.Channels[ch] is { } n)
                sb.Append(',').Append(n);
        sb.AppendLine();
        for (int k = 0; k < sw.Count; k++)
        {
            sb.Append((k * sw.Dt).ToString("0.######", CultureInfo.InvariantCulture));
            for (int ch = 0; ch < 4; ch++)
                if (sw.Channels[ch] is not null)
                    sb.Append(',').Append(sw.Samples[ch][k].ToString("0.#########", CultureInfo.InvariantCulture));
            sb.AppendLine();
        }
        File.WriteAllText(dlg.FileName, sb.ToString());
        MessageText.Text = $"exported {sw.Count} samples to {Path.GetFileName(dlg.FileName)}";
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "PNG (*.png)|*.png", FileName = SafeName(doc.Title) + ".png" };
        if (dlg.ShowDialog(this) != true)
            return;
        SavePng(Scope, dlg.FileName);
        MessageText.Text = $"exported {Path.GetFileName(dlg.FileName)}";
    }

    public static void SavePng(FrameworkElement element, string file)
    {
        double dpi = 96 * VisualTreeHelper.GetDpi(element).DpiScaleX;
        var bmp = new RenderTargetBitmap((int)(element.ActualWidth * dpi / 96), (int)(element.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bmp.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    // ---- self test (the editing logic, without clicking) ------------------------------------------

    /// <summary>Edits an example the way the mouse would and checks the results; returns the failures.</summary>
    public List<string> SelfTest()
    {
        var fails = new List<string>();
        void Check(bool ok, string what)
        {
            if (!ok)
                fails.Add(what);
        }
        sim.Paced = false;
        Load(ExampleLibrary.HarmonicOscillator(), null, start: true);
        sim.RunFor(0.1);
        int wires = doc.Wires.Count, pots = doc.Elements.Count(e => e.Kind == ElementKind.Potentiometer);

        // every cord of every example has a route
        foreach (var ex in ExampleLibrary.All)
        {
            var d = ex.Build();
            Panel.Document = d;
            for (int i = 0; i < d.Wires.Count; i++)
                Check(Panel.Route(d.Wires[i], i) is { Count: >= 2 }, $"route {ex.Title} {d.Wires[i]}");
        }
        Panel.Document = doc;

        // a potentiometer dropped onto the cord I1 -> I2.in1 goes into it
        var cord = doc.WireAt("I2", "in1")!;
        var route = Panel.Route(cord, doc.Wires.IndexOf(cord))!;
        var mid = new Point((route[0].X + route[1].X) / 2, route[0].Y);
        Panel.PlaceAt(ElementType.Potentiometer, mid);
        var p = doc.Elements.Last();
        Check(p.Kind == ElementKind.Potentiometer && p.Setting == 1, "new potentiometer at 1.000");
        Check(doc.Wires.Count == wires + 1, $"cords after insert: {doc.Wires.Count}");
        Check(doc.WireAt(p.Name, "in")?.From == "I1" && doc.WireAt("I2", "in1")?.From == p.Name, "pot is in the cord");
        Check(sim.Error is null, $"machine error: {sim.Error}");
        sim.RunFor(0.1);
        Check(sim.Latest!.Table.Terms.Length == 4, $"terms {sim.Latest!.Table.Terms.Length}");

        // scope channel, delete, undo, redo
        Panel.SetChannel(p.Name, 2);
        Check(doc.Scope.Channels[2] == p.Name, "channel C");
        sim.RunFor(0.01);
        Check(sim.Latest!.Table.HasSlot(p.Name), "probed potentiometer has a slot");
        Panel.DeleteSelection();
        Check(doc.Find(p.Name) is null && doc.Scope.Channels[2] is null, "deleted with its channel");
        Undo_Click(this, new RoutedEventArgs());
        Check(doc.Find(p.Name) is not null && doc.Scope.Channels[2] == p.Name, "undo brings it back");
        Undo_Click(this, new RoutedEventArgs());
        Undo_Click(this, new RoutedEventArgs());
        Check(doc.Wires.Count == wires && doc.Elements.Count(e => e.Kind == ElementKind.Potentiometer) == pots, "undo to the start");
        Redo_Click(this, new RoutedEventArgs());
        Check(doc.Wires.Count == wires + 1, "redo");

        // every cord stays at right angles and ends at its jacks, with every symbol turned
        static bool Orthogonal(List<Point> r) =>
            r.Zip(r.Skip(1)).All(q => Math.Abs(q.First.X - q.Second.X) < 0.01 || Math.Abs(q.First.Y - q.Second.Y) < 0.01);
        foreach (int rot in new[] { 90, 180, 270 })
            foreach (var ex in ExampleLibrary.All)
            {
                var d = ex.Build();
                foreach (var el in d.Elements)
                    el.Rotation = rot;
                Panel.Document = d;
                for (int i = 0; i < d.Wires.Count; i++)
                {
                    var w = d.Wires[i];
                    var r = Panel.Route(w, i);
                    Check(r is { Count: >= 2 } && Orthogonal(r) && r[0] == SymbolShape.OutputOf(d[w.From])
                          && r[^1] == SymbolShape.InputOf(d[w.To], w.Port).At, $"route {rot}° {ex.Title} {w.From}->{w.To}.{w.Port}");
                }
            }
        {
            // a summer turned by 90°: inputs on top, output at the bottom, the box 70 × 70 in place
            var d = ExampleLibrary.HarmonicOscillator();
            var s1 = d["S1"];
            s1.Rotation = 90;
            Check(SymbolShape.InputOf(s1, "in1") == (new Point(s1.X + 56, s1.Y), Entry.Top), $"turned input {SymbolShape.InputOf(s1, "in1")}");
            Check(SymbolShape.OutputOf(s1) == new Point(s1.X + 35, s1.Y + 70) && SymbolShape.OutputSide(s1) == Entry.Bottom, "turned output");
            var gen = new PanelElement { Name = "G1", Kind = ElementKind.Generator, X = 100, Y = 100, Rotation = 270 };
            Check(SymbolShape.Bounds(gen) == new Rect(100, 100, 56, 70) && SymbolShape.OutputSide(gen) == Entry.Top, "turned generator");
        }
        Panel.Document = doc;

        // R turns the selected symbol, undo turns it back
        Load(ExampleLibrary.HarmonicOscillator(), null, start: false);
        Panel.Rotate(doc["S1"], 90);
        Check(doc["S1"].Rotation == 90, "rotate right");
        Panel.Rotate(doc["S1"], -180);
        Check(doc["S1"].Rotation == 270, "rotate left twice");
        Undo_Click(this, new RoutedEventArgs());
        Check(doc["S1"].Rotation == 90, "undo rotation");
        Undo_Click(this, new RoutedEventArgs());
        Check(doc["S1"].Rotation == 0, "undo to unturned");

        // the rack's generator menu: frequency steps (1 Hz .. 50 kHz) and Other…; a step sets it, undo takes it back
        {
            Load(ExampleLibrary.All.First(x => x.Title.StartsWith("Low-pass")).Build(), null, start: false);
            var g = doc["G1"];
            double was = g.Frequency;
            var freq = Panel.ElementMenu(g, rack: true).Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "_Frequency");
            var steps = freq?.Items.OfType<MenuItem>().ToList() ?? [];
            Check(steps.Count == 16 && steps[0].Header as string == "1 Hz" && steps[^2].Header as string == "50 kHz" && steps[^1].Header as string == "_Other…",
                $"rack frequency menu: {string.Join(", ", steps.Select(m => m.Header))}");
            steps.FirstOrDefault(m => m.Header as string == "1 kHz")?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(g.Frequency == 1000, $"rack frequency step 1 kHz: {g.Frequency}");
            Undo_Click(this, new RoutedEventArgs());
            Check(doc["G1"].Frequency == was, $"undo the frequency step: {doc["G1"].Frequency}");
            Load(ExampleLibrary.HarmonicOscillator(), null, start: false);   // the steps below work on it
        }

        // moving segments of the cord I1 -> I2.in1 (across, then up and across)
        {
            int ci = doc.Wires.FindIndex(w => w.To == "I2" && w.Port == "in1");
            var before = Panel.Route(doc.Wires[ci], ci)!;
            // the vertical middle segment, 20 to the right
            var a = before[1];
            var b = before[2];
            bool vertical = Math.Abs(a.X - b.X) < 0.01;
            var grab = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            Check(vertical && Panel.DragSegment(grab, grab + new Vector(20, 7)), $"drag middle segment {string.Join(" ", before)}");
            var after = Panel.Route(doc.Wires[ci], ci)!;
            Check(Orthogonal(after) && after[0] == before[0] && after[^1] == before[^1], $"route after drag {string.Join(" ", after)}");
            Check(after.Any(q => Math.Abs(q.X - (a.X + 20)) <= 2.5 && q.X % 5 == 0), "segment moved by 20 (on the 5-unit snap)");
            // the first segment, at the output jack, 30 down: the jack end stays, a new short segment takes the move
            var first = new Point((after[0].X + after[1].X) / 2, after[0].Y);
            Check(Panel.DragSegment(first, first + new Vector(0, 30)), "drag first segment");
            var third = Panel.Route(doc.Wires[ci], ci)!;
            Check(Orthogonal(third) && third[0] == before[0] && third[^1] == before[^1] && third.Any(q => Math.Abs(q.Y - (before[0].Y + 30)) < 0.01),
                $"route after first-segment drag {string.Join(" ", third)}");
            // the symbol moves: the cord keeps its corners and stays at right angles
            doc["I2"].Y += 40;
            var moved = Panel.Route(doc.Wires[ci], ci)!;
            Check(Orthogonal(moved) && moved[^1] == SymbolShape.InputOf(doc["I2"], "in1").At, "route after the symbol moved");
            doc["I2"].Y -= 40;
            // saved and read back, then undone
            var back = PanelFile.Parse(PanelFile.Serialize(doc));
            Check(back.WireAt("I2", "in1")!.Route is { Count: > 0 }, "route saved");
            Undo_Click(this, new RoutedEventArgs());
            Undo_Click(this, new RoutedEventArgs());
            Check(doc.WireAt("I2", "in1")!.Route is null, "undo the drags");
        }

        // the global time scale and the info tabs
        TimeScaleBox.SelectedIndex = 1;
        Check(doc.Run.TimeScale == 10 && sim.Error is null, $"time scale ×10: {sim.Error}");
        Check(EquationsBox.Text.Contains("dI2/dt = −100·I1", StringComparison.Ordinal), "equations follow the time scale");
        Undo_Click(this, new RoutedEventArgs());
        Check(doc.Run.TimeScale == 1 && TimeScaleBox.SelectedIndex == 0, "undo time scale");

        // the rack: the same patch as modules and cables (design 6.8), in a rack made for it (6.9)
        Load(ExampleLibrary.HarmonicOscillator(), null, start: true);
        SetView(rack: true);
        {
            var L = Rack.Layout;
            Check(L.Jacks.Select(j => (Math.Round(j.At.X), Math.Round(j.At.Y))).Distinct().Count() == L.Jacks.Count, "rack: every jack in its own place");
            Check(L.Jacks.All(j => new Rect(L.Size).Contains(j.At)), "rack: jacks on the panel");
            Check(doc.Elements.Where(e => RackPlan.Modular(e.Kind)).All(e => L.Slot(e.Name) is not null), "rack: every element on a module");
            Check(doc.Rack!.Rows == 1 && L.Rows.Count == 2 && L.Slots.Count(s => s.Type?.Kind == ElementKind.Integrator) == 2, $"rack: made for the patch ({doc.Rack.Modules.Count} modules)");
            Check(L.Slots.Where(s => s.Type is not null).Select(s => s.Bounds).Distinct().Count() == L.Slots.Count(s => s.Type is not null), "rack: slots apart");
            Check(L.Slots.All(s => L.Slots.All(o => o == s || !o.Bounds.IntersectsWith(Rect.Inflate(s.Bounds, -1, -1)))), "rack: slots do not overlap");
            int scopeCables = doc.Scope.Channels.Count(c => c is not null);
            Check(Rack.Cables.Count == doc.Wires.Count + scopeCables, $"rack: one cable per cord and channel ({Rack.Cables.Count})");
            Check(Rack.Cables.Where(c => c.Wire is { } w).All(c => c.To == L.Input(c.Wire!.To, c.Wire.Port)!.At && L.OutputsOf(c.Source).Any(o => o.At == c.From)),
                  "rack: cables end at their jacks");
            // every example's cables, too
            foreach (var ex in ExampleLibrary.All)
            {
                var d = ex.Build();
                Rack.Document = d;
                Check(Rack.Cables.Count == d.Wires.Count + d.Scope.Channels.Count(c => c is not null), $"rack: cables of {ex.Title}");
            }
            Rack.Document = doc;

            int elements = doc.Elements.Count, modules = doc.Rack.Modules.Count, before = undo.Count;
            // a block of summers from the library, placed in the empty row
            Rack.Placing = RackModuleType.Get("summers4");
            Rack.Down(new Point(RackLayout.RowRect(1).X + 2.5 * RackLayout.Unit, RackLayout.RowRect(1).Y + 100), 1);
            var block = doc.Rack.Modules.Count == modules + 1 ? doc.Rack.Modules[^1] : null;
            Check(block is { Type: "summers4", Row: 1, At: 0 } && block.Elements.SequenceEqual(["S2", "S3", "S4", "S5"]) && Rack.Placing is null,
                  $"rack: a module placed from the library ({string.Join(",", block?.Elements ?? [])})");
            string sum = block?.Elements[^1] ?? "S5";
            // plug I1's output into the summer's in2: the summer, not in use yet, comes onto the patch
            Rack.Down(Rack.Layout.OutputsOf("I1")[2].At, 1);
            Rack.Up(Rack.Layout.Input(sum, "in2")!.At);
            Check(doc.Find(sum) is not null && doc.WireAt(sum, "in2")?.From == "I1", "rack: plugged into an unused summer");
            Check(doc.Elements.Count == elements + 1 && doc.Elements.Where(e => e.Name != sum).All(e => !SymbolShape.Bounds(e).IntersectsWith(SymbolShape.Bounds(doc[sum]))),
                  "rack: the new symbol goes where the editor has room");
            sim.RunFor(0.01);
            Check(sim.Error is null, $"rack plug: {sim.Error}");
            // the weight tag
            Rack.Down(RackLayout.WeightTag(Rack.Layout.Input(sum, "in2")!).TopLeft + new Vector(7, 7), 1);
            Rack.Up(new Point(1, 1));
            Check(doc.WireAt(sum, "in2")?.Weight == 10, "rack: weight 10 from the tag");
            // the summer's output to scope channel D
            Rack.Down(Rack.Layout.OutputsOf(sum)[0].At, 1);
            Rack.Up(Rack.Layout.Scope(3).At);
            Check(doc.Scope.Channels[3] == sum, "rack: on scope channel D");
            // the block moved by its plate, two units right
            var plate = Rack.Layout.Boxes.Single(b => b.Module == block).Plate;
            Rack.Down(new Point(plate.X + 20, plate.Y + 10), 1);
            Rack.Up(new Point(plate.X + 20 + 2 * RackLayout.Unit, plate.Y + 10));
            Check(block is { Row: 1, At: 2 } && Rack.Cables.Count == doc.Wires.Count + doc.Scope.Channels.Count(c => c is not null), $"rack: module moved ({block?.Row}, {block?.At})");
            // pull the cable at in2 and drop it nowhere
            Rack.Down(Rack.Layout.Input(sum, "in2")!.At, 1);
            Rack.Up(new Point(3, 3));
            Check(doc.WireAt(sum, "in2") is null, "rack: cable pulled");
            // the switch of a reference not in use: it comes onto the patch at −1
            Check(doc.Find("R4") is null, "R4 not in use");
            Rack.Down(RackLayout.SignSwitch(Rack.Layout.Slot("R4")!).TopLeft + new Vector(12, 22), 1);
            Check(doc.Find("R4") is { Setting: -1 }, "rack: reference switch");
            // the block removed with its summer in use
            Check(block is not null && Rack.RemoveModule(block, ask: false) && doc.Find(sum) is null && doc.Scope.Channels[3] is null, "rack: module removed with its element");
            Check(undo.Count == before + 8, $"rack: one undo step each ({undo.Count - before})");
            for (int i = 0; i < 8; i++)
                Undo_Click(this, new RoutedEventArgs());
            Check(doc.Find(sum) is null && doc.Find("R4") is null && doc.Elements.Count == elements && doc.Scope.Channels[3] is null
                  && doc.Rack!.Modules.Count == modules, "rack: undone");
            Check(Rack.Cables.Count == doc.Wires.Count + scopeCables && Rack.Layout.Rows.Count == 2, "rack: cables after undo");
            // a new patch keeps the rack, with nothing in use
            var types = doc.Rack.Modules.Select(m => m.Type).ToList();
            DiscardChanges();     // no question about saving the test's patch
            New_Click(this, new RoutedEventArgs());
            Check(doc.Elements.Count == 0 && doc.Rack!.Modules.Select(m => m.Type).SequenceEqual(types), "rack: a new patch starts from the last rack");
        }
        SetView(rack: false);
        // named potentiometer parameters (design 6.10)
        Load(ExampleLibrary.DampedMassSpring(), null, start: true);
        {
            var k = doc["P1"];
            int before = undo.Count;
            Check(Parameter.HasRange(k) && Parameter.Counter(k) == "39.48", $"parameter: k on the dial ({Parameter.Counter(k)})");
            Check(EquationsBox.Text.Contains("Parameters", StringComparison.Ordinal) && EquationsBox.Text.Contains("39.48 N/m", StringComparison.Ordinal), "parameter: in the equations");
            addressName = "P1";
            hoverName = null;
            Refresh();
            Check(Dvm.Text == "+39.478" && DvmCaption.Text.Contains("k spring", StringComparison.Ordinal), $"parameter: on the voltmeter ({Dvm.Text}, {DvmCaption.Text})");
            Panel.SetValue(k, 50);
            Check(k.Setting == 0.5, $"parameter: typed 50 N/m gives a = {k.Setting}");
            Panel.SetValue(k, 150);
            Check(k.Setting == 1, "parameter: kept at its maximum");
            Panel.SetParameter(k, "k spring", "N/m", 20, 100);
            Panel.SetValue(k, 20);
            Panel.Turn(k, -1, fine: false);
            Check(Math.Abs(k.Setting - 0.2) < 1e-9, $"parameter: the wheel stops at the minimum ({k.Setting})");
            Panel.SetParameter(k, "k spring", null, null, null);
            Check(!Parameter.HasRange(k) && Parameter.Counter(k) == "0.200", "parameter: range taken away, the dial shows a");
            Check(undo.Count == before + 5, $"parameter: one undo step each ({undo.Count - before})");
            for (int i = 0; i < 5; i++)
                Undo_Click(this, new RoutedEventArgs());
            k = doc["P1"];
            Check(Parameter.HasRange(k) && Math.Abs(Parameter.Value(k) - 4 * Math.PI * Math.PI) < 1e-3, "parameter: undone");
            sim.RunFor(0.01);
            Check(sim.Error is null, $"parameter patch runs: {sim.Error}");
            addressName = null;
        }
        // the board support package (design 6.11): switches, buttons, RGB LEDs
        Load(ExampleLibrary.SwitchAndLed(), null, start: true);
        {
            double? Now(string name) { sim.RunFor(0.05); Refresh(); return Panel.ValueOf(name); }
            var sw = doc["SW0"];
            int before = undo.Count;
            Check(sim.Error is null && Now("SW0") == 1, $"board: SW0 on in SIM ({Panel.ValueOf("SW0")})");
            Panel.Toggle(sw);
            Check(sw.Setting == 0 && Now("SW0") == 0, $"board: SW0 flipped off ({Panel.ValueOf("SW0")})");
            PushUndo();
            sw.OffValue = -1;
            OnChanged();
            Check(Now("SW0") == -1, $"board: off value −1 ({Panel.ValueOf("SW0")})");
            Panel.PlaceAt(ElementType.Button, new Point(60, 420));
            var btn = doc.Find("BTN0");
            Check(btn is not null, "board: a button placed");
            int placed = undo.Count;
            Panel.Press(btn!, true);
            Check(btn!.Setting == 1 && Now("BTN0") == 1 && undo.Count == placed, $"board: BTN0 pressed, no undo step ({Panel.ValueOf("BTN0")})");
            Panel.Press(btn, false);
            Check(btn.Setting == 0 && Now("BTN0") == 0, "board: BTN0 released");
            var channels = doc.Scope.Channels.ToArray();
            Panel.SetChannel("LD4", 2);
            Check(doc.Scope.Channels.SequenceEqual(channels), "board: an LED has no output for the scope");
            Check(!Panel.ElementMenu(doc["LD4"]).Items.OfType<MenuItem>().Any(m => (m.Header as string ?? "").Contains("Scope", StringComparison.Ordinal)),
                  "board: no scope menu on an LED");
            Check(EquationsBox.Text.Contains("LD4 g", StringComparison.Ordinal), "board: the LED in the equations");
            // the rack: the board's field, LED jacks inputs only, a click on SW1 brings it on, switched on
            SetView(rack: true);
            Check(Rack.Layout.Fields.Any(f => f.Title == BoardSupport.BoardName()) && Rack.Layout.Input("LD5", "b") is not null
                  && Rack.Layout.Jacks.All(j => !(j.Element == "LD4" && j.Kind == JackKind.Output)), "board: the ARTY Z7 field on the rack");
            Rack.Down(RackLayout.KeyArea(Rack.Layout.Slot("SW1")!).TopLeft + new Vector(20, 30), 1);
            Rack.Up(new Point(2, 2));
            Check(doc.Find("SW1") is { Setting: 1 } && Now("SW1") == 1, "board: SW1 switched on from the rack");
            SetView(rack: false);
            Check(undo.Count == before + 4, $"board: one undo step each ({undo.Count - before})");
            for (int i = 0; i < 4; i++)
                Undo_Click(this, new RoutedEventArgs());
            Check(doc.Find("SW1") is null && doc.Find("BTN0") is null && doc["SW0"] is { Setting: 1, OffValue: 0 }, "board: undone");
        }
        // SIM as the MAX1000 (design 4.12): the small machine, 2 µs frames, back to the Arty
        Load(ExampleLibrary.Lorenz(), null, start: true);
        UseProfile(BoardProfile.Max1000);
        sim.RunFor(0.05);
        Refresh();
        Check(sim.Error is null && sim.Latest?.Table.Formats.FrameSeconds == 2e-6 && MachineText.Text.StartsWith("SIM MAX1000", StringComparison.Ordinal),
              $"SIM as MAX1000: {sim.Error} {MachineText.Text} {TermsText.Text}");
        Check(paletteButtons.All(b => b.Type.Count(doc.Capacity) > 0 || b.Button.Visibility == Visibility.Collapsed) && doc.Capacity.Integrators == 8,
              "SIM as MAX1000: the small machine's palette");
        Check(Rack.Layout.Fields.Any(f => f.Title == "MAX1000") && Rack.Layout.Input("LED7", "in") is not null && Rack.Layout.Slot("BTN0") is not null
              && Rack.Layout.Slot("SW0") is null && Rack.Layout.Slot("LD4") is null, "SIM as MAX1000: the rack's MAX1000 field, LED0 … LED7 and USER");
        Panel.PlaceAt(ElementType.Lamp, new Point(900, 100));
        Check(doc.Find("LED0") is { Kind: ElementKind.Lamp }, "SIM as MAX1000: an LED placed as LED0");
        // the accelerometer: AX … AZ on the rack's ACCELEROMETER field, placed as AX, its full scale per patch
        Check(Rack.Layout.Fields.Any(f => f.Title == "ACCELEROMETER") && Rack.Layout.Slot("AZ") is not null
              && Rack.Layout.OutputsOf("AY").Count > 0, "SIM as MAX1000: the rack's ACCELEROMETER field");
        Panel.PlaceAt(ElementType.Accel, new Point(900, 200));
        Check(doc.Find("AX") is { Kind: ElementKind.Accel }, "SIM as MAX1000: an axis placed as AX");
        var accelMenu = new ContextMenu();
        Panel.AccelMenu(accelMenu, doc["AX"], rack: false);
        ((MenuItem)((MenuItem)accelMenu.Items[0]).Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(doc.Run.AccelFullScale == 8 && EquationsBox.Text.Contains("= a_x / 8 g", StringComparison.Ordinal),
              $"SIM as MAX1000: full scale ±8 g ({doc.Run.AccelFullScale})");
        var tilt = ExampleLibrary.All.Single(x => x.Title == "MAX1000: tilt the board");
        Load(tilt.Build(), null, start: true);
        sim.RunFor(3);
        Refresh();
        Check(sim.Error is null && Panel.ValueOf("I2") is > 0.75 and < 0.9, $"tilt the board: the ball at the right wall ({Panel.ValueOf("I2")})");
        Load(ExampleLibrary.HarmonicOscillator(), null, start: true);
        Check(doc.Profile == BoardProfile.Max1000, "SIM as MAX1000: a loaded patch keeps the machine");
        UseProfile(BoardProfile.ArtyZ7);
        sim.RunFor(0.01);
        Check(sim.Error is null && sim.Latest?.Table.Formats.FrameSeconds == 1e-6, "SIM as Arty Z7-20 again: the 1 µs frame");
        // the machine is finite: the 17th integrator is refused
        Load(new PanelDocument(), null, start: false);
        for (int i = 0; i < 17; i++)
            Panel.PlaceAt(ElementType.Integrator, new Point(100 + 90 * (i % 8), 100 + 100 * (i / 8)));
        Check(doc.Elements.Count == 16, $"integrators placed: {doc.Elements.Count}");
        Check(doc.Elements.All(e => doc.Rack?.ModuleOf(e.Name) is not null), "every placed symbol has a module on the rack");
        sim.RunFor(0.01);
        Check(sim.Error is null, $"16 open integrators: {sim.Error}");

        // F1 finds the manual (beside the program in a release, in docs/ in a build from source)
        Check(FindManual() is { } manual && new FileInfo(manual).Length > 100_000, $"manual: {FindManual()}");
        return fails;
    }

    // ---- headless rendering (checks without clicking) ---------------------------------------------

    /// <summary>A picture after a run: an example (by index) or a patch file; op = manual OP instead of the saved mode.</summary>
    public void RenderExample(string patch, string file, double seconds, bool peaks, bool op, string? tab = null, bool rack = false, string? probe = null, double? zoom = null)
    {
        InfoTabs.SelectedItem = tab switch { "eq" => EquationsTab, "scaling" => ScalingTab, _ => InfoTabs.Items[0] };
        SetView(rack);
        sim.Paced = false;
        var d = patch.EndsWith(".acpatch", StringComparison.OrdinalIgnoreCase)
            ? PanelFile.Load(patch)
            : ExampleLibrary.All[int.Parse(patch, CultureInfo.InvariantCulture)].Build();
        Load(d, null, start: !op);
        if (!patch.EndsWith(".acpatch", StringComparison.OrdinalIgnoreCase) && ExampleLibrary.All[int.Parse(patch, CultureInfo.InvariantCulture)].Board is { } needs)
            UseProfile(needs);
        if (op)
        {
            sim.RunFor(0.001);
            sim.OP();
        }
        sim.RunFor(seconds);
        Panel.ShowPeaks = peaks;
        addressName = probe;
        Rack.Addressed = rack ? probe : null;
        Refresh();
        if (tab == "scaling")
        {
            UpdateScaling();
            if (ScalingList.Items.Count > 0)
                ScalingList.SelectedIndex = 0;
        }
        UpdateLayout();
        ZoomToFit();
        if (zoom is { } z)
            CurrentZoom.ScaleX = CurrentZoom.ScaleY = z;
        UpdateLayout();
        var root = (FrameworkElement)Content;
        double dpi = 96;
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, dpi, dpi, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
