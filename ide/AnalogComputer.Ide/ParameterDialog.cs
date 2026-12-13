using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AnalogComputer.Panel;

namespace AnalogComputer.Ide;

/// <summary>
/// Potentiometer → Parameter… (design 6.10): a name, a unit and a range at full scale. An empty
/// maximum takes the range away; the potentiometer then shows its setting a again.
/// </summary>
public sealed class ParameterDialog : Window
{
    private readonly TextBox name = Box(), unit = Box(), minimum = Box(), maximum = Box();
    private readonly TextBlock problem = new() { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public string? ParameterName => name.Text;
    public string? ParameterUnit => unit.Text;
    public double? ParameterMinimum { get; private set; }
    public double? ParameterMaximum { get; private set; }

    private static TextBox Box() => new() { Width = 170, Margin = new Thickness(0, 3, 0, 3), FontSize = 13 };

    public ParameterDialog(PanelElement pot)
    {
        Title = $"Parameter of {pot.Name}";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        name.Text = pot.Label ?? "";
        unit.Text = pot.Unit ?? "";
        minimum.Text = Parameter.HasRange(pot) && pot.Minimum is { } min ? Parameter.Number(min) : "";
        maximum.Text = Parameter.HasRange(pot) ? Parameter.Number(pot.Maximum!.Value) : "";

        var grid = new Grid { Margin = new Thickness(14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string label, FrameworkElement field, string? hint = null)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetRow(l, r);
            Grid.SetRow(field, r);
            Grid.SetColumn(field, 1);
            field.ToolTip = hint;
            grid.Children.Add(l);
            grid.Children.Add(field);
        }
        Row("Name", name, "what the potentiometer stands for, such as k spring");
        Row("Unit", unit, "the parameter's unit, such as N/m (optional)");
        Row("Minimum", minimum, "the dial goes no lower (optional, 0 when empty)");
        Row("Maximum", maximum, "full scale: the dial's end, a = value / maximum; empty: no range, the dial shows a");
        var note = new TextBlock
        {
            Text = "Full scale: the dial's travel covers 0 … maximum, a = value / maximum.\nThe minimum only limits the dial.",
            Foreground = System.Windows.Media.Brushes.SlateGray,
            Margin = new Thickness(0, 8, 0, 0),
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
        ok.Click += (_, _) => Accept();
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        grid.Margin = new Thickness(0);
        panel.Children.Add(grid);
        panel.Children.Add(note);
        panel.Children.Add(problem);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
        };
    }

    private static bool Read(TextBox box, out double? value)
    {
        value = null;
        string t = box.Text.Trim().Replace(',', '.');
        if (t.Length == 0)
            return true;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
        {
            value = v;
            return true;
        }
        return false;
    }

    private void Accept()
    {
        if (!Read(minimum, out var min) || !Read(maximum, out var max))
        {
            problem.Text = "minimum and maximum are numbers";
            return;
        }
        if (Parameter.Check(min, max) is { } p)
        {
            problem.Text = p;
            return;
        }
        ParameterMinimum = min;
        ParameterMaximum = max;
        DialogResult = true;
    }
}
