// Pop-up 16-band graphic equalizer window. Changes are heard live.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mp3Tuner.Core;

namespace Mp3Tuner.UI;

public sealed class EqualizerWindow : Window
{
    private readonly EqualizerSettings eq;
    private readonly Slider[] bars = new Slider[16];
    private readonly TextBlock[] valueLabels = new TextBlock[16];
    private readonly CheckBox enabledCheck = new() { Content = "EQ on" };
    private readonly CheckBox exportCheck = new() { Content = "Also apply when processing files" };
    private readonly ComboBox presetBox = new() { Width = 160 };
    private readonly TextBlock headroomLabel = Palette.Label("", Palette.Muted, size: 12);
    private bool syncing;

    public EqualizerWindow(EqualizerSettings eq)
    {
        this.eq = eq;
        Title = "Equalizer — 16 band";
        Icon = Palette.AppIcon();
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Brush(Palette.Back);

        presetBox.Items.Add("Presets…");
        foreach (var k in EqualizerSettings.Presets.Keys) presetBox.Items.Add(k);
        presetBox.SelectedIndex = 0;
        presetBox.SelectionChanged += (_, _) =>
        {
            if (presetBox.SelectedIndex <= 0) return;
            eq.LoadPreset(EqualizerSettings.Presets[(string)presetBox.SelectedItem!]);
            presetBox.SelectedIndex = 0;
        };
        var reset = Palette.Button("Reset to flat", () => eq.LoadPreset(EqualizerSettings.Presets["Flat"]));
        enabledCheck.IsCheckedChanged += (_, _) => { if (!syncing) eq.Enabled = enabledCheck.IsChecked == true; };
        exportCheck.IsCheckedChanged += (_, _) => { if (!syncing) eq.ApplyWhenProcessing = exportCheck.IsChecked == true; };

        var grid = new Grid { Margin = new Thickness(6) };
        for (int i = 0; i < 16; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(52, GridUnitType.Pixel));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(220, GridUnitType.Pixel));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int i = 0; i < 16; i++)
        {
            int band = i;
            valueLabels[i] = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
            bars[i] = new Slider
            {
                Orientation = Orientation.Vertical, Minimum = -12, Maximum = 12, TickFrequency = 3,
                TickPlacement = TickPlacement.Outside, SmallChange = 0.5, LargeChange = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            bars[i].ValueChanged += (_, e) => { if (!syncing) eq.SetGain(band, Math.Round(e.NewValue, 1)); };
            bars[i].DoubleTapped += (_, _) => eq.SetGain(band, 0);       // double-click a slider to reset it
            double f = EqualizerSettings.Frequencies[i];
            var freq = new TextBlock
            {
                Text = f >= 1000 ? $"{f / 1000:0.##}k" : $"{f:0.#}",
                HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeight.Bold, FontSize = 12,
                Foreground = Palette.Brush(Palette.TextColor),
            };
            Grid.SetColumn(valueLabels[i], i); Grid.SetRow(valueLabels[i], 0);
            Grid.SetColumn(bars[i], i); Grid.SetRow(bars[i], 1);
            Grid.SetColumn(freq, i); Grid.SetRow(freq, 2);
            grid.Children.Add(valueLabels[i]);
            grid.Children.Add(bars[i]);
            grid.Children.Add(freq);
        }

        Content = new StackPanel
        {
            Margin = new Thickness(10),
            Spacing = 6,
            Children =
            {
                Palette.Row(enabledCheck, presetBox, reset, exportCheck),
                grid,
                Palette.Label("Hz.  Drag a slider up to boost, down to cut (±12 dB). Double-click a slider to reset it.", Palette.Muted, size: 12),
                headroomLabel,
            },
        };
        eq.Changed += OnEqChanged;
        SyncFromSettings();
    }

    private void OnEqChanged(object? sender, EventArgs e) => SyncFromSettings();

    private void SyncFromSettings()
    {
        syncing = true;
        for (int i = 0; i < 16; i++)
        {
            double g = eq.Gain(i);
            bars[i].Value = g;
            valueLabels[i].Text = g.ToString("+0.0;-0.0;0");
            valueLabels[i].Foreground = Palette.Brush(g == 0 ? Palette.Muted : g > 0 ? Palette.Good : Palette.AccentLight);
        }
        enabledCheck.IsChecked = eq.Enabled;
        exportCheck.IsChecked = eq.ApplyWhenProcessing;
        headroomLabel.Text = eq.HeadroomDb() > 0 && eq.Enabled
            ? $"Overall level lowered {eq.HeadroomDb():0.0} dB so boosted bands don't clip." : "";
        syncing = false;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason == WindowCloseReason.WindowClosing && !e.IsProgrammatic)
        {
            e.Cancel = true;        // keep the window (and its position) for next time
            Hide();
            return;
        }
        eq.Changed -= OnEqChanged;
        base.OnClosing(e);
    }
}
