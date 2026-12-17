// mp3_tuner main window (cross-platform).
//   Top-left:  song list (tree), sorted Z→A, coloured as songs are processed
//   Top-right: shift settings, method, A/B listening test, where to save
//   Bottom:    visualizers (waveform + live spectrum)

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mp3Tuner.Core;

namespace Mp3Tuner.UI;

public sealed class MainWindow : Window
{
    // ------------------------------------------------------------ song list model

    private enum SongStatus { Untouched, Processing, Done, Failed }

    private sealed class Song
    {
        public required string Path { get; init; }
        public SongStatus Status { get; set; }
        public string? OutputPath { get; set; }
        public string? Message { get; set; }
        public AudioInfo? Info { get; set; }
        public TreeViewItem Item { get; set; } = null!;
        public TextBlock Label { get; set; } = null!;
        public int ShownPercent { get; set; } = -1;
    }

    private static readonly Color BurntOrange = Palette.AccentLight;   // processing
    private static readonly Color DoneGreen = Palette.Good;
    private static readonly Color FailedRed = Palette.Bad;
    private static readonly string DefaultDeviceName = OperatingSystem.IsMacOS() ? "System default" : "Windows default";

    // ------------------------------------------------------------ state

    private readonly EqualizerSettings eq = new();
    private readonly Player player;
    private EqualizerWindow? eqWindow;
    private readonly List<Song> songs = [];
    private readonly Dictionary<string, (float[] Peaks, double Duration)> peaksCache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? cts;
    private bool processing, closeWhenProcessingStops, closingConfirmed;
    private (string? Original, string? Shifted, double ClipStart, string? LaneFile) abFiles;
    private int waveVersion;
    private bool suppressAutoplay;
    private readonly UserSettings saved;
    private bool abLooping;
    private enum TestKind { None, Song, Tone }
    private TestKind activeTest;
    private bool shownPlaying;
    private bool fillingOutputs;

    // ------------------------------------------------------------ controls

    private readonly Button playButton = new() { Content = "▶  Play" };
    private readonly Button stopButton = new() { Content = "■  Stop" };
    private readonly ToggleButton autoplayButton = new() { Content = "Autoplay: off" };
    private readonly Button eqButton = new() { Content = "Equalizer…" };
    private readonly Button processSelectedButton = new() { Content = "Process selected" };
    private readonly Button processAllButton = new() { Content = "Process all" };
    private readonly Button cancelProcessButton = new() { Content = "Cancel", IsEnabled = false };
    private readonly ComboBox outputBox = new() { Width = 170, VerticalAlignment = VerticalAlignment.Center };

    private readonly TreeView tree = new() { FontSize = 14 };
    private readonly TextBlock listHeader = Palette.Label("No songs loaded — use Open song / Open folder, or drop files here", Palette.Muted);
    private readonly WaveformView wave = new();
    private readonly SpectrumView spectrum = new();
    private readonly TextBlock timeLabel = Palette.Label("Click the waveform to jump there and play.", Color.FromRgb(220, 220, 220), size: 12);
    private readonly TextBlock statusText = Palette.Label("", size: 12);
    private readonly ProgressBar statusProgress = new() { Minimum = 0, Maximum = 1000, Width = 220, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer playTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Grid mainGrid = new();
    private readonly Grid topGrid = new();

    // shift settings
    private readonly NumericUpDown semisBox = new()
    {
        Minimum = -24, Maximum = 24, Increment = 1, Value = 0, FormatString = "0", Width = 120, FontSize = 20,
        FontWeight = FontWeight.Bold, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock intervalLabel = Palette.Label("", bold: true, size: 15);
    private readonly ComboBox keyBox = new() { Width = 110, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock keyLabel = Palette.Label("");
    private readonly ToggleButton fineToggle = new() { Content = "Fine tune…" };
    private readonly StackPanel finePanel = new() { IsVisible = false, Spacing = 4 };
    private readonly Slider fineBar = new() { Minimum = -50, Maximum = 50, TickFrequency = 10, TickPlacement = TickPlacement.BottomRight, Width = 300, SmallChange = 1, LargeChange = 10 };
    private readonly TextBlock fineLabel = Palette.Label("0.00 ¢");
    private readonly TextBlock readout = Palette.Label("", Palette.Muted, size: 12);
    private readonly RadioButton pitchOnlyRadio = new() { Content = "Keep speed, change pitch only (FFT / Rubber Band)", GroupName = "method", IsChecked = true };
    private readonly RadioButton tapeRadio = new() { Content = "Tape style: speed and pitch change together", GroupName = "method" };
    private readonly CheckBox formantsCheck = new() { Content = "Preserve formants (keeps voices natural on big shifts)", Margin = new Thickness(24, 0, 0, 0) };
    // A/B test
    private readonly NumericUpDown clipBox = new() { Minimum = 5, Maximum = 60, Increment = 1, Value = 20, FormatString = "0", Width = 110, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button abButton = new() { Content = "▶ A/B test selected song" };
    private readonly Button toneButton = new() { Content = "♪ Tone test (A4)" };
    private readonly ToggleButton aButton = new() { Content = "A  Original", Width = 120, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = false };
    private readonly ToggleButton bButton = new() { Content = "B  Shifted", Width = 120, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = false };
    private readonly CheckBox loopCheck = new() { Content = "Loop", IsChecked = true };
    // output
    private readonly RadioButton tunedFolderRadio = new() { GroupName = "output", IsChecked = true,
        Content = $"In a \"{Tuner.TunedFolderName}\" folder beside each song  ({Tuner.TunedFolderName}{Path.DirectorySeparatorChar}song (+2 st).mp3)" };
    private readonly RadioButton folderRadio = new() { Content = "Into folder:", GroupName = "output" };
    private readonly TextBox folderBox = new() { Width = 260, VerticalAlignment = VerticalAlignment.Center };

    // ------------------------------------------------------------ construction

    public MainWindow()
    {
        saved = UserSettings.Load();
        player = new Player(eq);
        Title = "mp3_tuner";
        Icon = Palette.AppIcon();
        Background = Palette.Brush(Palette.Back);
        MinWidth = 1000;
        MinHeight = 680;
        Width = saved.WindowWidth;
        Height = saved.WindowHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (saved.WindowX != int.MinValue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(saved.WindowX, saved.WindowY);
        }
        if (saved.Maximized) WindowState = WindowState.Maximized;

        var root = new DockPanel();
        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        var status = BuildStatusBar();
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(status);
        root.Children.Add(BuildBody());
        Content = root;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        playTimer.Tick += (_, _) => OnPlayTimer();
        eq.Changed += (_, _) => eqButton.Content = eq.IsActive() ? "Equalizer (on)…" : "Equalizer…";
        Palette.MakeAccent(abButton);

        ApplySavedSettings();
        UpdateReadout();
        UpdateButtons();
        playTimer.Start();
    }

    private Control BuildToolbar()
    {
        var openSong = Palette.Button("Open song…", () => _ = OpenSongClicked());
        var openFolder = Palette.Button("Open folder…", () => _ = OpenFolderClicked());
        var help = Palette.Button("?", ShowHelp, 32);
        var saveSettings = Palette.Button("Save settings", () => _ = SaveSettingsClicked());
        ToolTip.SetTip(help, "How to use mp3_tuner (F1)");
        ToolTip.SetTip(autoplayButton, "When on, clicking a song in the list loads it and plays it.");
        ToolTip.SetTip(processSelectedButton, "Process the selected song (or every song in the selected folder).");
        ToolTip.SetTip(processAllButton, "Process every song in the list that isn't done yet.");
        ToolTip.SetTip(saveSettings, "Remember the current settings for next time.");
        ToolTip.SetTip(outputBox, "Which speakers / headphones to play through");

        playButton.Click += (_, _) => PlaySelected();
        stopButton.Click += (_, _) => StopAll();
        autoplayButton.IsCheckedChanged += (_, _) => autoplayButton.Content = autoplayButton.IsChecked == true ? "Autoplay: ON" : "Autoplay: off";
        eqButton.Click += (_, _) => ShowEqualizer();
        processSelectedButton.Click += (_, _) => _ = ProcessSongs(SelectedSongs(), onlyUnfinished: false);
        processAllButton.Click += (_, _) => _ = ProcessSongs(songs.ToList(), onlyUnfinished: true);
        cancelProcessButton.Click += (_, _) => cts?.Cancel();
        outputBox.DropDownOpened += (_, _) => FillOutputDevices(CurrentDeviceName());   // pick up newly plugged-in devices
        outputBox.SelectionChanged += (_, _) => OutputDeviceChanged();

        Control Sep() => new Border { Width = 1, Background = Palette.Brush(Palette.Border), Margin = new Thickness(4, 6) };
        var left = new WrapPanel
        {
            ItemSpacing = 4, LineSpacing = 4,
            Children =
            {
                openSong, openFolder, Sep(), playButton, stopButton, autoplayButton, Sep(), eqButton, Sep(),
                processSelectedButton, processAllButton, cancelProcessButton,
            },
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Palette.Label("Output:"), outputBox, help, saveSettings } };
        DockPanel.SetDock(right, Dock.Right);
        return new Border
        {
            Background = Palette.Brush(Palette.Surface),
            BorderBrush = Palette.Brush(Palette.Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 4),
            Child = new DockPanel { Children = { right, left } },
            [TextElement.FontSizeProperty] = 13.0,
            Resources = { ["ButtonPadding"] = new Thickness(8, 4) },
        };
    }

    private Control BuildStatusBar()
    {
        TextBlock Legend(string text, Color c) => new() { Text = text, Foreground = Palette.Brush(c), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        var legends = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { statusProgress, Legend("●  untouched", Palette.TextColor), Legend("●  processing", BurntOrange), Legend("●  done", DoneGreen), Legend("●  failed", FailedRed) },
        };
        DockPanel.SetDock(legends, Dock.Right);
        statusText.TextWrapping = TextWrapping.NoWrap;
        statusText.TextTrimming = TextTrimming.CharacterEllipsis;
        return new Border
        {
            Background = Palette.Brush(Palette.Surface),
            BorderBrush = Palette.Brush(Palette.Border),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 4),
            Child = new DockPanel { Children = { legends, statusText } },
        };
    }

    private Control BuildBody()
    {
        // top: song list | settings
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(Math.Max(280, saved.ListWidth), GridUnitType.Pixel) { MinWidth = 250 });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(5, GridUnitType.Pixel));
        topGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 380 });
        listHeader.TextWrapping = TextWrapping.NoWrap;
        listHeader.TextTrimming = TextTrimming.PathSegmentEllipsis;
        var header = new Border { Background = Palette.Brush(Palette.Raised), Padding = new Thickness(8, 5), Child = listHeader };
        DockPanel.SetDock(header, Dock.Top);
        tree.Background = Palette.Brush(Palette.Back);
        tree.SelectionChanged += (_, _) => OnSongSelected();
        tree.ContextMenu = BuildSongMenu();
        var list = new DockPanel { Children = { header, tree } };
        Grid.SetColumn(list, 0);
        var split1 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Palette.Brush(Palette.Border) };
        Grid.SetColumn(split1, 1);
        var settings = new ScrollViewer { Content = BuildSettingsPanel(), Padding = new Thickness(8), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(settings, 2);
        topGrid.Children.Add(list);
        topGrid.Children.Add(split1);
        topGrid.Children.Add(settings);

        // bottom: waveform | spectrum
        var vis = new Grid { ColumnDefinitions = new ColumnDefinitions("62*,4,38*"), Background = Palette.Brush(Palette.VisualBack) };
        Grid.SetColumn(wave, 0);
        Grid.SetColumn(spectrum, 2);
        vis.Children.Add(wave);
        vis.Children.Add(spectrum);
        wave.SeekRequested += OnWaveClicked;
        var timeBar = new Border { Background = Palette.Brush(Color.FromRgb(32, 34, 40)), Padding = new Thickness(6, 3), Child = timeLabel };
        DockPanel.SetDock(timeBar, Dock.Top);
        var bottom = new DockPanel { Children = { timeBar, vis } };

        mainGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star) { MinHeight = 200 });
        mainGrid.RowDefinitions.Add(new RowDefinition(5, GridUnitType.Pixel));
        mainGrid.RowDefinitions.Add(new RowDefinition(Math.Max(150, saved.VisualizerHeight), GridUnitType.Pixel) { MinHeight = 150 });
        var split2 = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = Palette.Brush(Palette.Border) };
        Grid.SetRow(topGrid, 0);
        Grid.SetRow(split2, 1);
        Grid.SetRow(bottom, 2);
        mainGrid.Children.Add(topGrid);
        mainGrid.Children.Add(split2);
        mainGrid.Children.Add(bottom);
        return mainGrid;
    }

    private ContextMenu BuildSongMenu()
    {
        var play = new MenuItem { Header = "▶  Play" };
        var ab = new MenuItem { Header = "A/B test this song" };
        var process = new MenuItem { Header = "Process this song" };
        string where = OperatingSystem.IsMacOS() ? "Finder" : "Explorer";
        var showOriginal = new MenuItem { Header = $"Show original in {where}" };
        var showOutput = new MenuItem { Header = $"Show processed file in {where}" };
        play.Click += (_, _) => PlaySelected();
        ab.Click += (_, _) => _ = ABTestClicked();
        process.Click += (_, _) => _ = ProcessSongs(SelectedSongs(), onlyUnfinished: false);
        showOriginal.Click += (_, _) => ShowInFileManager(SelectedSong()?.Path);
        showOutput.Click += (_, _) => ShowInFileManager(SelectedSong()?.OutputPath);
        var menu = new ContextMenu { Items = { play, ab, process, new Separator(), showOriginal, showOutput } };
        menu.Opening += (_, e) =>
        {
            var song = SelectedSong();
            if (song == null && SelectedSongs().Count == 0) { e.Cancel = true; return; }
            play.IsEnabled = song != null;
            ab.IsEnabled = song != null;
            process.IsEnabled = !processing;
            process.Header = song == null ? "Process the songs in this folder" : "Process this song";
            showOriginal.IsEnabled = song != null;
            showOutput.IsEnabled = song?.OutputPath != null && File.Exists(song.OutputPath);
        };
        return menu;
    }

    private static void ShowInFileManager(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            if (OperatingSystem.IsMacOS()) Process.Start("open", ["-R", path]);
            else if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else Process.Start("xdg-open", Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private Control BuildSettingsPanel()
    {
        keyBox.Items.Add("(not set)");
        foreach (var k in Tuner.KeyNames) keyBox.Items.Add(k);
        keyBox.SelectedIndex = 0;
        readout.MaxWidth = 470;

        finePanel.Children.Add(Palette.Row(fineBar, fineLabel));
        finePanel.Children.Add(Palette.Row(Palette.Button("Fine tune = 0", () => SetFine(0)),
                                         Palette.Button("A440 → A432", () => SetFine(Tuner.HzToCents(432))),
                                         Palette.Button("A440 → A444", () => SetFine(Tuner.HzToCents(444)))));
        finePanel.Children.Add(Palette.Row(Palette.Button("−1 ¢", () => SetFine(Fine() - 1), 56), Palette.Button("+1 ¢", () => SetFine(Fine() + 1), 56),
                                         Palette.Label("Resets to 0 whenever songs are loaded.", Palette.Muted, size: 12)));

        aButton.Click += (_, _) => SetAB(false);
        bButton.Click += (_, _) => SetAB(true);
        abButton.Click += (_, _) => _ = ABTestClicked();
        toneButton.Click += (_, _) => _ = ToneTestClicked();

        var panel = new StackPanel
        {
            Children =
            {
                Palette.Group("Pitch shift",
                    Palette.Row(Palette.Label("Shift by", size: 15), Palette.Button("−", () => StepSemis(-1), 36), semisBox,
                              Palette.Button("+", () => StepSemis(1), 36), Palette.Label("semitones", size: 15)),
                    intervalLabel,
                    Palette.Row(Palette.Label("Song key:"), keyBox, keyLabel),
                    Palette.Row(fineToggle),
                    finePanel,
                    readout),
                Palette.Group("Method", pitchOnlyRadio, tapeRadio, formantsCheck),
                Palette.Group("Listening test (A/B)",
                    Palette.Row(Palette.Label("Clip:"), clipBox, Palette.Label("seconds from the cursor"), abButton),
                    Palette.Row(aButton, bButton, loopCheck),
                    Palette.Row(toneButton),
                    Palette.Label("While a test plays: A / B switch instantly. Space or Esc stops (or click the test's button again).", Palette.Muted, size: 12)),
                Palette.Group("Save processed songs  (originals are never changed)",
                    tunedFolderRadio,
                    Palette.Row(folderRadio, folderBox, Palette.Button("Browse…", () => _ = BrowseOutputFolder()))),
            },
        };
        semisBox.ValueChanged += (_, _) => UpdateReadout();
        clipBox.ValueChanged += (_, _) => { if (clipBox.Value == null) clipBox.Value = 20; };
        fineBar.ValueChanged += (_, _) => UpdateReadout();
        keyBox.SelectionChanged += (_, _) => UpdateReadout();
        pitchOnlyRadio.IsCheckedChanged += (_, _) => UpdateReadout();
        fineToggle.IsCheckedChanged += (_, _) => finePanel.IsVisible = fineToggle.IsChecked == true;
        folderBox.TextChanged += (_, _) => { if (folderBox.IsFocused) folderRadio.IsChecked = true; };
        return panel;
    }

    // ------------------------------------------------------------ output devices

    private string CurrentDeviceName() =>
        outputBox.SelectedIndex > 0 ? outputBox.SelectedItem as string ?? "" : "";

    /// <summary>List the system default plus every playback device, keeping the given one selected.</summary>
    private void FillOutputDevices(string selectName)
    {
        fillingOutputs = true;
        outputBox.Items.Clear();
        outputBox.Items.Add(DefaultDeviceName);
        var devices = Player.ListOutputDevices();
        foreach (var d in devices) outputBox.Items.Add(d);
        int i = string.IsNullOrEmpty(selectName) ? -1 : devices.IndexOf(selectName);
        outputBox.SelectedIndex = i < 0 ? 0 : i + 1;
        fillingOutputs = false;
        if (i < 0 && !string.IsNullOrEmpty(selectName))
            statusText.Text = $"The saved output device isn't connected — using the {DefaultDeviceName.ToLowerInvariant()}.";
        player.DeviceIndex = i;
    }

    /// <summary>Switch output device; whatever is playing carries on through the new one.</summary>
    private void OutputDeviceChanged()
    {
        if (fillingOutputs || outputBox.SelectedIndex < 0) return;
        int newIndex = outputBox.SelectedIndex - 1;
        if (newIndex == player.DeviceIndex) return;
        bool wasPlaying = player.IsPlaying, isAB = player.IsAB, useB = player.UseB, wasLooping = abLooping;
        double pos = player.Position;
        string? file = player.LaneFile;
        player.DeviceIndex = newIndex;
        if (!wasPlaying) return;
        try
        {
            if (isAB && abFiles.Original != null)
            {
                player.PlayAB(abFiles.Original, abFiles.Shifted!, abFiles.ClipStart, abFiles.LaneFile, useB);
                abLooping = wasLooping;
            }
            else if (file != null) PlayFile(file, pos);
            statusText.Text = "Playing through: " + outputBox.SelectedItem;
        }
        catch (Exception ex)
        {
            statusText.Text = "Can't play through that device: " + ex.Message;
        }
    }

    // ------------------------------------------------------------ help / equalizer

    private void ShowHelp()
    {
        try
        {
            Directory.CreateDirectory(Tuner.TempFolder);
            string path = Path.Combine(Tuner.TempFolder, "help.html");
            using (var s = typeof(MainWindow).Assembly.GetManifestResourceStream("help.html")!)
            using (var r = new StreamReader(s))
            {
                string html = r.ReadToEnd();
                if (OperatingSystem.IsMacOS())
                    html = html.Replace("Windows default", "System default").Replace("Explorer", "Finder");
                File.WriteAllText(path, html);
            }
            _ = Launcher.LaunchFileInfoAsync(new FileInfo(path));      // opens in the default browser
        }
        catch (Exception ex)
        {
            statusText.Text = "Couldn't open the help page: " + ex.Message;
        }
    }

    private void ShowEqualizer()
    {
        eqWindow ??= new EqualizerWindow(eq);
        if (!eqWindow.IsVisible) eqWindow.Show(this);
        eqWindow.Activate();
    }

    // ------------------------------------------------------------ drag and drop

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = !processing && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    /// <summary>Drop songs and/or folders anywhere on the window to load them.</summary>
    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var dropped = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
        if (dropped.Length == 0) return;
        statusText.Text = "Looking for songs…";
        var files = await Task.Run(() => ExpandPaths(dropped));
        if (files.Count == 0)
        {
            statusText.Text = "No MP3 or WAV files in what was dropped.";
            return;
        }
        saved.LastFolder = Directory.Exists(dropped[0]) ? dropped[0] : Path.GetDirectoryName(dropped[0]) ?? "";
        LoadSongs(files, playFirst: files.Count == 1);
    }

    /// <summary>
    /// Files as they are; folders searched with all their subfolders. "Tuned" subfolders (where processed
    /// songs are saved) are skipped, so finished songs don't show up again as new ones.
    /// </summary>
    internal static List<string> ExpandPaths(IEnumerable<string> paths)
    {
        var opts = new EnumerationOptions { IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        var result = new List<string>();
        var pending = new Stack<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                pending.Push(p);
                while (pending.Count > 0)
                {
                    string folder = pending.Pop();
                    result.AddRange(Directory.EnumerateFiles(folder, "*", opts).Where(Tuner.IsSupported));
                    foreach (var sub in Directory.EnumerateDirectories(folder, "*", opts))
                        if (!Tuner.IsTunedFolder(sub)) pending.Push(sub);
                }
            }
            else if (File.Exists(p) && Tuner.IsSupported(p)) result.Add(p);
        }
        return result;
    }

    // ------------------------------------------------------------ shift settings

    private int Semitones() => (int)(semisBox.Value ?? 0);
    private double Fine() => Math.Round(fineBar.Value, 2);
    private double TotalCents() => Semitones() * 100 + Fine();

    private ShiftSettings CurrentShift() => new()
    {
        Cents = TotalCents(),
        Mode = tapeRadio.IsChecked == true ? ShiftMode.Tape : ShiftMode.PitchOnly,
        PreserveFormants = formantsCheck.IsChecked == true,
    };

    private void StepSemis(int delta) => semisBox.Value = Math.Clamp((semisBox.Value ?? 0) + delta, semisBox.Minimum, semisBox.Maximum);
    private void SetFine(double cents) => fineBar.Value = Math.Round(Math.Clamp(cents, -50, 50), 2);

    private void UpdateReadout()
    {
        if (semisBox.Value == null) { semisBox.Value = 0; return; }
        int semis = Semitones();
        intervalLabel.Text = Tuner.IntervalName(semis);
        fineLabel.Text = Fine().ToString("+0.00;-0.00;0.00") + " ¢";
        string? newKey = keyBox.SelectedIndex > 0 ? Tuner.NewKey((string)keyBox.SelectedItem!, semis) : null;
        keyLabel.Text = newKey == null ? "(pick the song's key to see the new key)" : "→  new key: " + newKey;
        fineToggle.Content = Fine() == 0 ? "Fine tune…" : $"Fine tune: {Fine():+0.00;-0.00} ¢";
        fineToggle.Foreground = Palette.Brush(Fine() == 0 ? Palette.TextColor : BurntOrange);
        double ratio = Tuner.CentsToRatio(TotalCents());
        string text = $"{Tuner.DescribeShift(TotalCents())}  ·  frequency ×{ratio:F6}  ·  A4 440 Hz → {440 * ratio:F2} Hz";
        if (Fine() != 0) text += "  ·  ⚠ fine tune is on: notes land between semitones";
        readout.Text = text;
        readout.Foreground = Palette.Brush(Fine() != 0 ? BurntOrange : Palette.Muted);
        formantsCheck.IsEnabled = pitchOnlyRadio.IsChecked == true;
    }

    // ------------------------------------------------------------ loading songs

    private async Task<IStorageFolder?> StartFolder(string path) =>
        string.IsNullOrEmpty(path) || !Directory.Exists(path) ? null : await StorageProvider.TryGetFolderFromPathAsync(path);

    private async Task OpenSongClicked()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open song",
            AllowMultiple = true,
            SuggestedStartLocation = await StartFolder(saved.LastFolder),
            FileTypeFilter = [new FilePickerFileType("Songs (MP3, WAV)") { Patterns = ["*.mp3", "*.wav"] }],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (paths.Length == 0) return;
        saved.LastFolder = Path.GetDirectoryName(paths[0]) ?? "";
        LoadSongs(paths, playFirst: paths.Length == 1);
    }

    private async Task OpenFolderClicked()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Pick a folder of songs (subfolders included)",
            SuggestedStartLocation = await StartFolder(saved.LastFolder),
        });
        string? folder = picked.FirstOrDefault()?.TryGetLocalPath();
        if (folder == null) return;
        saved.LastFolder = folder;
        statusText.Text = "Looking for songs…";
        var files = await Task.Run(() => ExpandPaths([folder]));
        LoadSongs(files, playFirst: false);
    }

    /// <summary>"Track 10" after "Track 9": numbers compared by value, letters ignoring case.</summary>
    internal static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                string na = a[si..i].TrimStart('0'), nb = b[sj..j].TrimStart('0');
                int c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    /// <summary>Replace the list with these songs, sorted Z→A (grouped by folder when there are several).</summary>
    private void LoadSongs(IEnumerable<string> paths, bool playFirst)
    {
        if (processing)
        {
            _ = Dialogs.Ask(this, "Wait for processing to finish (or cancel it) before loading new songs.");
            return;
        }
        StopAll();
        SetFine(0);                          // fine tune resets whenever songs are loaded
        songs.Clear();
        tree.Items.Clear();
        ClearVisualizers("Select a song to see its waveform");

        var descending = Comparer<string>.Create((x, y) => NaturalCompare(y, x));   // natural order, Z→A
        var list = paths.Where(Tuner.IsSupported).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var folders = list.GroupBy(p => Path.GetDirectoryName(p) ?? "", StringComparer.OrdinalIgnoreCase)
                          .OrderBy(g => g.Key, descending).ToList();
        foreach (var grp in folders)
        {
            ItemCollection parent = tree.Items;
            if (folders.Count > 1)
            {
                var folderItem = new TreeViewItem
                {
                    Header = new TextBlock { Text = "📁 " + grp.Key, Foreground = Palette.Brush(Palette.Muted) },
                    IsExpanded = true,
                };
                ToolTip.SetTip(folderItem, grp.Key);
                tree.Items.Add(folderItem);
                parent = folderItem.Items;
            }
            foreach (var p in grp.OrderBy(x => Path.GetFileName(x), descending))
            {
                var label = new TextBlock { Text = Path.GetFileName(p), Foreground = Palette.Brush(Palette.TextColor) };
                var s = new Song { Path = p, Label = label };
                s.Item = new TreeViewItem { Header = label, Tag = s };
                ToolTip.SetTip(s.Item, p);
                s.Item.DoubleTapped += (_, _) => PlaySelected();
                s.Item.Tapped += (_, _) => OnSongClicked(s);
                s.Item.AddHandler(PointerPressedEvent, (_, e) =>     // right-click selects the song first
                {
                    if (e.GetCurrentPoint(s.Item).Properties.IsRightButtonPressed) tree.SelectedItem = s.Item;
                }, RoutingStrategies.Tunnel);
                parent.Add(s.Item);
                songs.Add(s);
            }
        }
        listHeader.Text = songs.Count == 0 ? "No MP3 or WAV files found"
            : $"{songs.Count} song{(songs.Count == 1 ? "" : "s")}" +
              (folders.Count == 1 ? $" in {folders[0].Key}" : $" in {folders.Count} folders") + "   (Z → A)";
        statusText.Text = songs.Count == 0 ? "No songs found." : "Click a song to load it into the visualizers.";
        if (songs.Count > 0)
        {
            // Selecting the first song loads it into the visualizers. A single song also starts
            // playing when Autoplay is on; a whole folder never starts by itself.
            suppressAutoplay = !playFirst;
            tree.SelectedItem = songs[0].Item;
            suppressAutoplay = false;
        }
        UpdateButtons();
    }

    private Song? SelectedSong() => (tree.SelectedItem as TreeViewItem)?.Tag as Song;

    /// <summary>The selected song, or every song under the selected folder.</summary>
    private List<Song> SelectedSongs()
    {
        if (tree.SelectedItem is not TreeViewItem item) return [];
        if (item.Tag is Song s) return [s];
        return item.Items.OfType<TreeViewItem>().Select(c => c.Tag).OfType<Song>().ToList();
    }

    // ------------------------------------------------------------ selecting / playing

    private void OnSongSelected()
    {
        UpdateButtons();
        if (SelectedSong() is not { } s) return;
        ShowSong(s, autoplayButton.IsChecked == true && !suppressAutoplay);
    }

    private void OnSongClicked(Song s)
    {
        // Clicking the song that's already selected (and not playing): start it, like the first click does.
        if (SelectedSong() == s && autoplayButton.IsChecked == true && !player.IsPlaying && !suppressAutoplay) PlaySelected();
    }

    /// <summary>Load the song's waveform(s) into the visualizer, and play it if asked.</summary>
    private async void ShowSong(Song s, bool play)
    {
        int version = Interlocked.Increment(ref waveVersion);
        StopAll();
        ClearVisualizers("Loading waveform…");
        wave.CursorTime = 0;
        if (play) PlayFile(s.Path, 0);
        try
        {
            var original = await GetPeaks(s.Path);
            (float[] Peaks, double Duration)? shifted = null;
            if (s.OutputPath != null && File.Exists(s.OutputPath)) shifted = await GetPeaks(s.OutputPath);
            if (version != waveVersion) return;           // the user has moved on to another song
            wave.Lanes.Clear();
            wave.Lanes.Add(new WaveformView.Lane { Title = "Original — " + Path.GetFileName(s.Path), FilePath = s.Path,
                                                   Peaks = original.Peaks, Duration = original.Duration, Color = Palette.OriginalBlue });
            if (shifted.HasValue)
                wave.Lanes.Add(new WaveformView.Lane { Title = "Shifted — " + Path.GetFileName(s.OutputPath!), FilePath = s.OutputPath!,
                                                       Peaks = shifted.Value.Peaks, Duration = shifted.Value.Duration, Color = Palette.ShiftedGreen });
            wave.Message = null;
        }
        catch (Exception ex)
        {
            if (version != waveVersion) return;
            wave.Message = "Could not read this file: " + ex.Message;
        }
        wave.InvalidateVisual();
    }

    private async Task<(float[] Peaks, double Duration)> GetPeaks(string path)
    {
        if (peaksCache.TryGetValue(path, out var cached)) return cached;
        var result = await Task.Run(() => Tuner.ReadPeaks(path, 4000));
        peaksCache[path] = result;
        return result;
    }

    private void ClearVisualizers(string message)
    {
        wave.Lanes.Clear();
        wave.Message = message;
        wave.HighlightStart = -1;
        wave.PlayLane = -1;
        wave.InvalidateVisual();
        spectrum.Clear();
    }

    private void PlaySelected()
    {
        var s = SelectedSong();
        if (s == null)
        {
            statusText.Text = "Select a song in the list first.";
            return;
        }
        PlayFile(wave.Lanes.FirstOrDefault()?.FilePath ?? s.Path, wave.CursorTime);
    }

    private void PlayFile(string path, double startSec)
    {
        abLooping = false;
        try
        {
            player.PlayFile(path, startSec);
            statusText.Text = "Playing " + Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            statusText.Text = "Can't play this file: " + ex.Message;
        }
        UpdateButtons();
    }

    private void StopAll()
    {
        abLooping = false;
        player.StopPlayback();
        wave.PlayLane = -1;
        wave.HighlightStart = -1;
        wave.InvalidateVisual();
        UpdateButtons();
    }

    private void OnWaveClicked(int lane, double seconds)
    {
        wave.CursorTime = seconds;
        PlayFile(wave.Lanes[lane].FilePath, seconds);      // click = jump there and play that lane
    }

    private void OnPlaybackFinished()
    {
        if (abFiles.Original != null && loopCheck.IsChecked == true && abLooping)
        {
            try
            {
                player.PlayAB(abFiles.Original, abFiles.Shifted!, abFiles.ClipStart, abFiles.LaneFile, bButton.IsChecked == true);
            }
            catch (Exception ex)
            {
                abLooping = false;
                statusText.Text = "Playback stopped: " + ex.Message;
            }
        }
        wave.PlayLane = -1;
        wave.InvalidateVisual();
        UpdateButtons();
    }

    private void OnPlayTimer()
    {
        if (player.CheckFinished()) OnPlaybackFinished();
        if (player.IsPlaying != shownPlaying) UpdateButtons();      // keep Stop buttons in step with the sound
        if (player.IsPlaying)
        {
            double pos = player.Position;
            int lane = wave.Lanes.FindIndex(l => string.Equals(l.FilePath, player.LaneFile, StringComparison.OrdinalIgnoreCase));
            wave.PlayLane = lane;
            wave.PlayTime = pos;
            double total = lane >= 0 ? wave.Lanes[lane].Duration : 0;
            timeLabel.Text = (player.IsAB ? (player.UseB ? "B  Shifted" : "A  Original") + "   " : "") +
                             $"{Draw.FormatTime(pos)} / {Draw.FormatTime(total)}" +
                             (lane >= 0 ? "   ·   " + wave.Lanes[lane].Title : "");
            spectrum.Feed(player.RecentSamples(4096), player.SampleRate);
            wave.InvalidateVisual();
        }
        else spectrum.Feed(null, 44100);
    }

    // ------------------------------------------------------------ A/B listening test

    private async Task ABTestClicked()
    {
        if (player.IsAB && activeTest == TestKind.Song) { StopAll(); return; }     // button says "Stop A/B test"
        var s = SelectedSong();
        if (s == null)
        {
            statusText.Text = "Select a song in the list first.";
            return;
        }
        var settings = CurrentShift();
        double length = (double)(clipBox.Value ?? 20);
        abButton.IsEnabled = toneButton.IsEnabled = false;
        statusText.Text = "Making the A/B clip…";
        try
        {
            s.Info ??= await Task.Run(() => Tuner.Probe(s.Path));
            var info = s.Info;
            double start = Math.Max(0, Math.Min(wave.CursorTime, info.Duration - length));
            length = Math.Min(length, info.Duration - start);
            var files = await Task.Run(() => Tuner.RenderABClip(s.Path, info, start, length, settings));
            activeTest = TestKind.Song;
            StartAB(files.Original, files.Shifted, start, s.Path);
            wave.HighlightStart = start;
            wave.HighlightLength = length;
            statusText.Text = $"A/B test: {settings}.  Press A (original) or B (shifted) to switch.";
        }
        catch (Exception ex)
        {
            statusText.Text = "A/B test failed: " + ex.Message;
        }
        finally
        {
            abButton.IsEnabled = toneButton.IsEnabled = true;
            abButton.Focus();            // keep focus off the number boxes so Space / A / B keep working
            UpdateButtons();
        }
    }

    private async Task ToneTestClicked()
    {
        if (player.IsAB && activeTest == TestKind.Tone) { StopAll(); return; }     // button says "Stop tone test"
        var settings = CurrentShift();
        abButton.IsEnabled = toneButton.IsEnabled = false;
        statusText.Text = "Making the tone test…";
        try
        {
            var files = await Task.Run(() => Tuner.RenderToneTest(settings));
            activeTest = TestKind.Tone;
            StartAB(files.Original, files.Shifted, 0, null);
            statusText.Text = $"Tone test: A = A4 440 Hz, B = {440 * Tuner.CentsToRatio(settings.Cents):F2} Hz ({settings}).  Press A or B.";
        }
        catch (Exception ex)
        {
            statusText.Text = "Tone test failed: " + ex.Message;
        }
        finally
        {
            abButton.IsEnabled = toneButton.IsEnabled = true;
            toneButton.Focus();
            UpdateButtons();
        }
    }

    private void StartAB(string original, string shifted, double clipStart, string? laneFile)
    {
        abFiles = (original, shifted, clipStart, laneFile);
        player.PlayAB(original, shifted, clipStart, laneFile, useB: false);
        abLooping = true;
        SetAB(false);
        UpdateButtons();
    }

    private void SetAB(bool useB)
    {
        player.UseB = useB;
        aButton.IsChecked = !useB;
        bButton.IsChecked = useB;
        // The one you're hearing lights up in its waveform color (blue = original, green = shifted).
        aButton.Background = Palette.Brush(!useB && player.IsAB ? Color.FromRgb(40, 85, 140) : Palette.Raised);
        bButton.Background = Palette.Brush(useB && player.IsAB ? Color.FromRgb(30, 115, 65) : Palette.Raised);
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (HandleKey(e.Key)) e.Handled = true;
    }

    /// <summary>Window-wide keys. Returns true when the key was used.</summary>
    private bool HandleKey(Key key)
    {
        if (key == Key.F1) { ShowHelp(); return true; }
        if (key == Key.Escape && player.IsPlaying) { StopAll(); return true; }    // Esc always stops the sound
        // Only the folder box takes typed text; in the number boxes and lists Space / A / B still control playback.
        if (folderBox.IsKeyboardFocusWithin) return false;
        if (player.IsAB && key is Key.A or Key.B) { SetAB(key == Key.B); return true; }
        if (key == Key.Space)
        {
            if (player.IsPlaying) StopAll();
            else PlaySelected();
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------ processing

    private async Task ProcessSongs(List<Song> targets, bool onlyUnfinished)
    {
        if (processing) return;
        if (onlyUnfinished) targets = targets.Where(s => s.Status != SongStatus.Done).ToList();
        if (targets.Count == 0)
        {
            statusText.Text = songs.Count == 0 ? "Load some songs first." : "Nothing left to process.";
            return;
        }
        var settings = CurrentShift();          // fine tune applies to every song in the batch
        var eqSnap = eq.Snapshot();
        bool useEq = eqSnap.ApplyWhenProcessing && eqSnap.IsActive();
        if (settings.Cents == 0 && !useEq &&
            await Dialogs.Ask(this, "No pitch shift is set (0 semitones). Process anyway? The files would just be re-saved.", "Yes", "No") != "Yes")
            return;
        string? outFolder = null;
        if (folderRadio.IsChecked == true)
        {
            outFolder = (folderBox.Text ?? "").Trim();
            if (outFolder == "" || !Directory.Exists(outFolder))
            {
                await Dialogs.Ask(this, $"Pick an existing folder to save into (or choose the \"{Tuner.TunedFolderName}\" folder option).");
                return;
            }
        }

        // Work out every output name first (unique, never the original).
        var plan = new List<(Song Song, string Dst)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in targets)
        {
            string dst = Tuner.DefaultOutputPath(s.Path, settings.Cents, settings.Mode, outFolder);
            for (int n = 2; !used.Add(dst); n++)
                dst = Path.Combine(Path.GetDirectoryName(dst)!, $"{Path.GetFileNameWithoutExtension(dst)} ({n}){Path.GetExtension(dst)}");
            plan.Add((s, dst));
        }
        var existing = plan.Where(p => File.Exists(p.Dst)).ToList();
        if (existing.Count > 0)
        {
            string? answer = await Dialogs.Ask(this, $"{existing.Count} of the output files already exist.",
                                               "Overwrite them", "Skip those songs", "Cancel");
            if (answer is null or "Cancel") return;
            if (answer == "Skip those songs")
            {
                foreach (var p in existing)
                {
                    p.Song.OutputPath = p.Dst;
                    p.Song.Message = "Output already existed (skipped).";
                    SetStatus(p.Song, SongStatus.Done);
                }
                plan = plan.Except(existing).ToList();
            }
        }

        processing = true;
        cts = new CancellationTokenSource();
        var token = cts.Token;
        UpdateButtons();
        statusProgress.IsVisible = true;
        statusProgress.Value = 0;
        int finished = 0, failed = 0;
        for (int i = 0; i < plan.Count; i++)
        {
            if (token.IsCancellationRequested) break;
            var (s, dst) = plan[i];
            int index = i;
            SetStatus(s, SongStatus.Processing, 0);
            s.Item.BringIntoView();                    // keep the current song in view
            statusText.Text = $"Processing {index + 1} of {plan.Count}: {Path.GetFileName(s.Path)}   ({settings})";
            try
            {
                s.Info ??= await Task.Run(() => Tuner.Probe(s.Path));
                var info = s.Info;
                var songEq = useEq ? eqSnap : null;
                IProgress<double> prog = new Progress<double>(f =>
                {
                    if (s.Status != SongStatus.Processing) return;
                    SetStatus(s, SongStatus.Processing, f);
                    statusProgress.Value = (index + f) / plan.Count * 1000;
                });
                await Task.Run(() => Tuner.Export(s.Path, dst, settings.Cents, settings.Mode, info, settings.PreserveFormants,
                                                  prog.Report, token, songEq));
                s.OutputPath = dst;
                s.Message = $"Saved: {dst}";
                peaksCache.Remove(dst);
                SetStatus(s, SongStatus.Done);
                finished++;
                if (SelectedSong() == s && !player.IsPlaying) ShowSong(s, play: false);
            }
            catch (OperationCanceledException)
            {
                SetStatus(s, SongStatus.Untouched);
            }
            catch (Exception ex)
            {
                s.Message = ex.Message;
                SetStatus(s, SongStatus.Failed);
                failed++;
            }
            statusProgress.Value = (index + 1.0) / plan.Count * 1000;
        }

        bool wasCancelled = token.IsCancellationRequested;
        processing = false;
        cts.Dispose();
        cts = null;
        statusProgress.IsVisible = false;
        statusText.Text = $"{finished} done" + (failed > 0 ? $", {failed} failed (hover a red song to see why)" : "") +
                          (wasCancelled ? " — cancelled." : ".");
        UpdateButtons();
        if (closeWhenProcessingStops) { closingConfirmed = true; Close(); }
    }

    private void SetStatus(Song s, SongStatus status, double fraction = 0)
    {
        string name = Path.GetFileName(s.Path);
        int percent = (int)(fraction * 100);
        if (s.Status == status && status == SongStatus.Processing && percent == s.ShownPercent) return;
        s.Status = status;
        s.ShownPercent = percent;
        switch (status)
        {
            case SongStatus.Untouched:
                s.Label.Foreground = Palette.Brush(Palette.TextColor);
                s.Label.Text = name;
                ToolTip.SetTip(s.Item, s.Path);
                break;
            case SongStatus.Processing:
                s.Label.Foreground = Palette.Brush(BurntOrange);
                s.Label.Text = $"{name}   — processing {percent}%";
                break;
            case SongStatus.Done:
                s.Label.Foreground = Palette.Brush(DoneGreen);
                s.Label.Text = name + "   ✓";
                ToolTip.SetTip(s.Item, s.Path + Environment.NewLine + s.Message);
                break;
            case SongStatus.Failed:
                s.Label.Foreground = Palette.Brush(FailedRed);
                s.Label.Text = name + "   ✗ failed";
                ToolTip.SetTip(s.Item, s.Path + Environment.NewLine + s.Message);
                break;
        }
    }

    // ------------------------------------------------------------ misc UI

    private void UpdateButtons()
    {
        playButton.IsEnabled = SelectedSong() != null;
        stopButton.IsEnabled = player.IsPlaying;
        processSelectedButton.IsEnabled = !processing && SelectedSongs().Count > 0;
        processAllButton.IsEnabled = !processing && songs.Count > 0;
        cancelProcessButton.IsEnabled = processing;
        aButton.IsEnabled = bButton.IsEnabled = player.IsAB;
        if (!player.IsAB) SetAB(false);
        // While a listening test plays, its own button becomes its Stop button.
        bool testing = player.IsAB;
        abButton.Content = testing && activeTest == TestKind.Song ? "■  Stop A/B test" : "▶ A/B test selected song";
        toneButton.Content = testing && activeTest == TestKind.Tone ? "■  Stop tone test" : "♪ Tone test (A4)";
        shownPlaying = player.IsPlaying;
    }

    private async Task BrowseOutputFolder()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Save processed songs into…",
            SuggestedStartLocation = await StartFolder(folderBox.Text ?? ""),
        });
        string? folder = picked.FirstOrDefault()?.TryGetLocalPath();
        if (folder == null) return;
        folderBox.Text = folder;
        folderRadio.IsChecked = true;
    }

    // ------------------------------------------------------------ user settings

    private void ApplySavedSettings()
    {
        semisBox.Value = Math.Clamp(saved.Semitones, -24, 24);
        tapeRadio.IsChecked = saved.Mode == "Tape";
        pitchOnlyRadio.IsChecked = saved.Mode != "Tape";
        formantsCheck.IsChecked = saved.PreserveFormants;
        int keyIndex = Array.IndexOf(Tuner.KeyNames, saved.SongKey);
        keyBox.SelectedIndex = keyIndex + 1;
        autoplayButton.IsChecked = saved.Autoplay;
        FillOutputDevices(saved.OutputDeviceName);
        eq.LoadPreset(saved.EqGains);
        eq.Enabled = saved.EqEnabled;
        eq.ApplyWhenProcessing = saved.EqApplyWhenProcessing;
        clipBox.Value = Math.Clamp(saved.ClipSeconds, 5, 60);
        loopCheck.IsChecked = saved.LoopAB;
        folderBox.Text = saved.OutputFolder;
        tunedFolderRadio.IsChecked = saved.UseTunedFolder;
        folderRadio.IsChecked = !saved.UseTunedFolder;
        SetFine(0);
    }

    private async Task SaveSettingsClicked()
    {
        saved.Semitones = Semitones();
        saved.Mode = tapeRadio.IsChecked == true ? "Tape" : "PitchOnly";
        saved.PreserveFormants = formantsCheck.IsChecked == true;
        saved.SongKey = keyBox.SelectedIndex > 0 ? (string)keyBox.SelectedItem! : "";
        saved.Autoplay = autoplayButton.IsChecked == true;
        saved.OutputDeviceName = CurrentDeviceName();
        saved.EqGains = Enumerable.Range(0, 16).Select(eq.Gain).ToArray();
        saved.EqEnabled = eq.Enabled;
        saved.EqApplyWhenProcessing = eq.ApplyWhenProcessing;
        saved.ClipSeconds = (int)(clipBox.Value ?? 20);
        saved.LoopAB = loopCheck.IsChecked == true;
        saved.UseTunedFolder = tunedFolderRadio.IsChecked == true;
        saved.OutputFolder = (folderBox.Text ?? "").Trim();
        saved.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            saved.WindowX = Position.X;
            saved.WindowY = Position.Y;
            saved.WindowWidth = Width;
            saved.WindowHeight = Height;
        }
        saved.ListWidth = topGrid.ColumnDefinitions[0].ActualWidth;
        saved.VisualizerHeight = mainGrid.RowDefinitions[2].ActualHeight;
        try
        {
            saved.Save();
            statusText.Text = "Settings saved. They'll be loaded next time mp3_tuner starts. (Fine tune always starts at 0.)";
        }
        catch (Exception ex)
        {
            await Dialogs.Ask(this, "Couldn't save settings: " + ex.Message);
        }
    }

    // ------------------------------------------------------------ closing

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (processing && !closingConfirmed)
        {
            e.Cancel = true;
            _ = AskToStopAndClose();
            return;
        }
        base.OnClosing(e);
    }

    private async Task AskToStopAndClose()
    {
        if (await Dialogs.Ask(this, "Songs are still being processed. Stop and close?", "Yes", "No") != "Yes") return;
        closeWhenProcessingStops = true;        // close once the current file has been cleaned up
        cts?.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        playTimer.Stop();
        player.Dispose();
        eqWindow?.Close();
        Tuner.CleanTempFolder();
        base.OnClosed(e);
    }

    // ---- hooks for the snapshot mode and the self-test

    internal void SnapshotLoad(string[] paths, bool processAll)
    {
        autoplayButton.IsChecked = false;           // never make sound during a snapshot
        if (paths.Length > 0) LoadSongs(ExpandPaths(paths), playFirst: false);
        if (processAll)
        {
            semisBox.Value = 2;
            _ = ProcessSongs(songs.ToList(), onlyUnfinished: true);
        }
    }

    internal bool IsProcessing => processing;
    internal void ShowEqualizerForSnapshot() => ShowEqualizer();
    internal EqualizerWindow? EqualizerWindowForSnapshot => eqWindow;

    internal void TestStartTone(string original, string shifted)
    {
        loopCheck.IsChecked = true;
        activeTest = TestKind.Tone;
        StartAB(original, shifted, 0, null);
    }

    internal void TestClickToneButton() => toneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Press a key as if typed in the window; optionally with the semitone box focused first.</summary>
    internal void TestPressKey(Key key, bool focusSemitoneBox)
    {
        if (focusSemitoneBox) semisBox.Focus();
        HandleKey(key);
    }

    internal bool TestIsPlaying => player.IsPlaying;
    internal string TestToneButtonText => toneButton.Content as string ?? "";
}
