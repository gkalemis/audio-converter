using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AudioConverter;

public partial class App : Application { }

internal sealed class QueueFile(string path, Track[] tracks) : INotifyPropertyChanged
{
    private string status = "";
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public Track[] Tracks { get; } = tracks;
    public Track Track { get; set; } = tracks[0];
    public string CustomName { get; set; } = "";
    public string BaseName => string.IsNullOrWhiteSpace(CustomName)
        ? System.IO.Path.GetFileNameWithoutExtension(Path) : CustomName.Trim();
    public string Description => Track.Label + (Track.Duration > 0 ? $" · {TimeSpan.FromSeconds(Track.Duration):g}" : "");
    public string Status { get => status; set { status = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<QueueFile> files = [];
    private static readonly Choice[] mixChoices = [new("Keep source layout", 0), new("Convert to stereo", 1)];
    private static readonly Choice[] depthChoices = [new("Automatic", 0), new("16-bit", 16),
        new("24-bit", 24), new("32-bit", 32)];
    private static readonly Choice[] rateChoices = [new("Automatic", 0), new("22.05 kHz", 22050), new("24 kHz", 24000), new("32 kHz", 32000),
        new("44.1 kHz", 44100), new("48 kHz", 48000), new("88.2 kHz", 88200), new("96 kHz", 96000),
        new("176.4 kHz", 176400), new("192 kHz", 192000)];
    private static readonly Dictionary<string, string> speakers = new()
    {
        ["mono"] = "C", ["stereo"] = "L   R", ["2.1"] = "L   R  ·  LFE",
        ["3.0"] = "L   C   R", ["3.1"] = "L   C   R  ·  LFE",
        ["quad"] = "L   R  /  RL   RR", ["5.0"] = "L   C   R  /  RL   RR",
        ["5.0(side)"] = "L   C   R  /  SL   SR", ["5.1"] = "L   C   R  /  RL   RR  ·  LFE",
        ["5.1(side)"] = "L   C   R  /  SL   SR  ·  LFE",
        ["6.1"] = "L   C   R  /  SL   SR  /  RC  ·  LFE",
        ["7.1"] = "L   C   R  /  SL   SR  /  RL   RR  ·  LFE",
        ["7.1(wide)"] = "L   C   R  /  WL   WR  /  RL   RR  ·  LFE",
        ["7.1(wide-side)"] = "L   C   R  /  WL   WR  /  SL   SR  ·  LFE"
    };
    private string? destination;
    private string? lastOutput;
    private bool updating = true;
    private bool busy;
    private CancellationTokenSource? conversion;

    public MainWindow()
    {
        InitializeComponent();
        VersionLabel.Text = ReleaseVersion;
        Title = $"Audio Converter · {ReleaseVersion}";
        Queue.ItemsSource = files;
        Formats.ItemsSource = Engine.Formats;
        Formats.SelectedIndex = 0;
        SampleRates.ItemsSource = rateChoices;
        SampleRates.SelectedIndex = 0;
        Compression.ItemsSource = Enumerable.Range(0, 13);
        Compression.SelectedItem = 5;
        updating = false;
        FormatChanged(null, null);
        SelectFile(null, null);
    }

    internal static string ReleaseVersion => "v" + typeof(MainWindow).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    private void ShowAbout(object sender, RoutedEventArgs e) =>
        new AboutWindow { Owner = this }.ShowDialog();

    private void FormatChanged(object? sender, SelectionChangedEventArgs? e)
    {
        if (updating || Formats.SelectedItem is not Format format) return;
        if (sender == Qualities) { Refresh(); return; }
        updating = true;
        bool copy = format.Encoder == "copy";
        if (sender == Formats || sender == null)
        {
            int previous = (Modes.SelectedItem as Choice)?.Value ?? 0;
            Modes.ItemsSource = copy ? new[] { new Choice("Copy original audio", 2) } : mixChoices;
            Modes.SelectedIndex = copy ? 0 : Math.Min(previous, 1);
        }

        bool flac = format.Encoder == "flac";
        bool wav = format.Encoder == "pcm";
        int previousQuality = (Qualities.SelectedItem as Choice)?.Value ?? 192;
        Choice[] options;
        if (copy || flac || wav)
            options = [new(copy ? "Source bitrate" : flac ? "Lossless FLAC" : "Uncompressed PCM", -1)];
        else
        {
            var rates = new List<int> { 32, 64, 128, 160, 192, 224, 256, 320 };
            if (format.Encoder != "libmp3lame" &&
                (Modes.SelectedItem as Choice)?.Value == 0 && files.Any(file => file.Track.Channels > 2))
                rates.AddRange([384, 448, 512, 640]);
            options = [.. rates.Select(rate => new Choice($"{rate} kbps", rate)), new("Variable bitrate (VBR)", -3),
                new("Custom bitrate", -2)];
        }
        Qualities.ItemsSource = options;
        Qualities.SelectedItem = options.FirstOrDefault(q => q.Value == previousQuality)
            ?? options.FirstOrDefault(q => q.Value == 192) ?? options[0];
        int previousDepth = (Depths.SelectedItem as Choice)?.Value ?? 0;
        Depths.ItemsSource = depthChoices.Take(wav || flac ? 4 : 1).ToArray();
        Depths.SelectedItem = (Depths.ItemsSource as Choice[])!.FirstOrDefault(q => q.Value == previousDepth)
            ?? depthChoices[0];
        Modes.IsEnabled = !copy;
        Qualities.IsEnabled = !(copy || flac || wav);
        SampleRates.IsEnabled = !copy;
        Depths.IsEnabled = wav || flac;
        Compression.IsEnabled = flac;
        updating = false;
        Refresh();
    }

    private Profile CurrentProfile()
    {
        var quality = ((Choice)Qualities.SelectedItem).Value;
        if (quality == -2) quality = int.TryParse(CustomRate.Text, out int rate) && rate > 0 ? rate : 0;
        return new((Format)Formats.SelectedItem, (Mix)((Choice)Modes.SelectedItem).Value, quality,
            ((Choice)SampleRates.SelectedItem).Value, ((Choice)Depths.SelectedItem).Value,
            (int)Compression.SelectedItem);
    }

    private void Refresh()
    {
        FolderLabel.Text = destination ?? "Same folder as each source";
        CustomRate.Visibility = (Qualities.SelectedItem as Choice)?.Value == -2
            ? Visibility.Visible : Visibility.Collapsed;
        var profile = CurrentProfile();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string selectedPreview = "";
        int ready = 0;
        foreach (var file in files)
        {
            string? error = Engine.Validate(file.Track, profile);
            string message;
            try
            {
                if (error is not null) message = error;
                else
                {
                    message = Target(file, profile, targets);
                    ready++;
                }
            }
            catch (Exception ex) { message = ex.Message; }
            file.Status = error is null && Path.IsPathFullyQualified(message) ? $"→ {Path.GetFileName(message)}" : message;
            if (error is null && Path.IsPathFullyQualified(message) && EstimateSize(profile, file.Track) is { } size)
                file.Status += $" · {size}";
            if (file == Queue.SelectedItem) selectedPreview = message;
        }
        Preview.Text = selectedPreview.Length > 0 ? selectedPreview : "Select a file to see its output path.";
        var source = (Queue.SelectedItem as QueueFile)?.Track;
        string layout = profile.Mix == Mix.Stereo ? "stereo" : source?.Speakers ?? "";
        LayoutPreview.Text = layout.Length > 0 ? $"Output speakers · {layout}" : source?.LayoutLabel ?? "Output speakers";
        SpeakerIndicators.ItemsSource = speakers.TryGetValue(layout, out string? positions)
            ? positions.Split([' ', '/', '·'], StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
        OutputSummary.Text = source is null ? "" : $"{source.Codec.ToUpperInvariant()} {source.LayoutLabel} → "
            + $"{profile.Format.Label} {(layout.Length > 0 ? layout : source.LayoutLabel)} · {QualitySummary(profile, source)}";
        SizeEstimate.Text = source is null || Engine.Validate(source, profile) is not null
            ? "" : $"Estimated size: {EstimateSize(profile, source) ?? "unavailable"}";
        Footer.Text = files.Count == 0 ? "Add files to begin." : $"{ready} of {files.Count} ready to convert.";
        ConvertButton.IsEnabled = !busy && ready > 0;
        TrackSettings.IsEnabled = !busy && Queue.SelectedItem is QueueFile;
    }

    private static string QualitySummary(Profile profile, Track source)
    {
        if (profile.Mix == Mix.Copy) return source.Bitrate > 0 ? $"{source.Bitrate / 1000} kbps (source)" : "Source bitrate";
        if (profile.Format.Encoder == "flac") return "Lossless";
        if (profile.Format.Encoder == "pcm")
        {
            int rate = profile.Rate > 0 ? profile.Rate : source.Rate;
            int depth = Engine.OutputDepth(source, profile);
            int channels = profile.Mix == Mix.Stereo ? 2 : source.Channels;
            double kbps = rate * (double)depth * channels / 1000;

            return $"{depth}-bit PCM · {kbps:0.#} kbps";
        }
        return profile.Quality switch { > 0 => $"{profile.Quality} kbps target", -3 => "VBR", _ => "Enter a bitrate" };
    }

    private static string? EstimateSize(Profile profile, Track source)
    {
        if (source.Duration <= 0) return null;
        string codec = profile.Format.Encoder;
        int channels = profile.Mix == Mix.Stereo ? 2 : source.Channels;
        int rate = profile.Rate > 0 ? profile.Rate : source.Rate;
        double bytesPerBitrate = source.Duration / 8;
        double pcmBitrate = rate * (double)Engine.OutputDepth(source, profile) * channels;

        if (profile.Mix == Mix.Copy)
            return source.Bitrate > 0 ? $"≈ {FormatBytes(source.Bitrate * bytesPerBitrate)}" : null;
        if (codec == "pcm")
            return pcmBitrate > 0 ? $"≈ {FormatBytes(pcmBitrate * bytesPerBitrate + 100)}" : null;
        if (codec == "flac")
            return pcmBitrate > 0 ? ApproximateRange(pcmBitrate * 0.4, pcmBitrate * 0.85) : null;
        if (profile.Quality > 0)
            return $"≈ {FormatBytes(profile.Quality * 1000 * bytesPerBitrate)}";
        if (profile.Quality != -3) return null;

        int stereoTarget = codec == "libopus" && channels > 2 ? 384 : 192;
        if (codec != "libopus" && channels > 2) stereoTarget *= channels / 2;
        return ApproximateRange(stereoTarget * 650.0, stereoTarget * 1400.0);

        string ApproximateRange(double lowBitrate, double highBitrate) =>
            $"{FormatBytes(lowBitrate * bytesPerBitrate)}–{FormatBytes(highBitrate * bytesPerBitrate)} (rough)";
    }

    private static string FormatBytes(double bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1_000_000_000:0.##} GB",
        >= 1_000_000 => $"{bytes / 1_000_000:0.##} MB",
        >= 1_000 => $"{bytes / 1_000:0.##} KB",
        _ => $"{bytes:0} B"
    };

    private string Target(QueueFile file, Profile profile, ISet<string>? queued = null) =>
        Engine.OutputPath(destination ?? Path.GetDirectoryName(file.Path)!, file.BaseName,
            profile.Format.Extension, queued);

    private void SelectFile(object? sender, SelectionChangedEventArgs? e)
    {
        if (updating || busy) return;
        updating = true;
        var file = Queue.SelectedItem as QueueFile;
        Tracks.ItemsSource = file?.Tracks;
        Tracks.SelectedItem = file?.Track;
        NewName.Text = file?.CustomName ?? "";
        updating = false;
        Refresh();
    }

    private void SelectTrack(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Queue.SelectedItem is not QueueFile file || Tracks.SelectedItem is not Track track)
            return;
        file.Track = track;
        file.Changed(nameof(QueueFile.Description));
        FormatChanged(null, null);
    }

    private void SettingsChanged(object sender, RoutedEventArgs e)
    {
        if (updating || busy) return;
        if (sender == NewName && Queue.SelectedItem is QueueFile file) file.CustomName = NewName.Text;
        Refresh();
    }

    private async void OpenFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true,
            Filter = "Audio and video|*.mp3;*.aac;*.m4a;*.ogg;*.oga;*.opus;*.wav;*.flac;*.ac3;*.eac3;*.ec3;*.thd;*.truehd;*.dts;*.dtshd;*.mka;*.mkv;*.mp4;*.mov;*.webm;*.wma;*.aiff;*.aif;*.m4v|All files|*.*" };
        if (dialog.ShowDialog(this) == true) await AddFiles(dialog.FileNames);
    }

    private void DragFiles(object sender, DragEventArgs e)
    {
        e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropFiles(object sender, DragEventArgs e)
    {
        if (!busy && e.Data.GetData(DataFormats.FileDrop) is string[] paths) await AddFiles(paths);
        e.Handled = true;
    }

    private async Task AddFiles(IEnumerable<string> paths)
    {
        SetBusy(true);
        Footer.Text = "Reading source tracks…";
        var errors = new List<string>();
        try
        {
            foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (files.Any(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                try
                {
                    if (!File.Exists(path)) throw new IOException("Select a file.");
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var tracks = await Engine.Probe(path, timeout.Token);
                    if (tracks.Length == 0) throw new IOException("No audio track found.");
                    files.Add(new QueueFile(path, tracks));
                }
                catch (Exception error) { errors.Add($"{Path.GetFileName(path)}: {error.Message}"); }
            }
        }
        finally { SetBusy(false); }
        if (Queue.SelectedIndex < 0 && files.Count > 0) Queue.SelectedIndex = 0;
        FormatChanged(null, null);
        if (errors.Count > 0) MessageBox.Show(this, string.Join("\n\n", errors.Take(8)),
            "Some files could not be opened", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RemoveFile(object sender, RoutedEventArgs e)
    {
        foreach (var file in Queue.SelectedItems.Cast<QueueFile>().ToArray()) files.Remove(file);
        if (Queue.SelectedIndex < 0 && files.Count > 0) Queue.SelectedIndex = 0;
        FormatChanged(null, null);
    }

    private void UseSourceFolder(object sender, RoutedEventArgs e) { destination = null; Refresh(); }
    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose output folder" };
        if (dialog.ShowDialog(this) == true) { destination = dialog.FolderName; Refresh(); }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        Settings.IsEnabled = Queue.IsEnabled = TrackSettings.IsEnabled = OpenButton.IsEnabled = RemoveButton.IsEnabled = !value;
        ConvertButton.IsEnabled = !value && files.Count > 0;
        CancelButton.IsEnabled = value && conversion is not null;
    }

    private async void ConvertFiles(object sender, RoutedEventArgs e)
    {
        var profile = CurrentProfile();
        var jobs = new List<(QueueFile File, string Target)>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (Engine.Validate(file.Track, profile) is { } error) { file.Status = error; continue; }
            try { jobs.Add((file, Target(file, profile, reserved))); }
            catch (Exception ex) { file.Status = ex.Message; }
        }
        if (jobs.Count == 0) return;

        using var cancel = new CancellationTokenSource();
        conversion = cancel;
        SetBusy(true);
        int completed = 0, failed = 0;
        Progress.Value = 0;
        try
        {
            foreach (var job in jobs)
            {
                if (cancel.IsCancellationRequested) break;
                double offset = completed + failed;
                Footer.Text = $"Converting {job.File.Name}";
                job.File.Status = "Converting…";
                var progress = new Progress<double>(value =>
                {
                    if (busy && completed + failed == offset && !cancel.IsCancellationRequested)
                    {
                        Progress.Value = (offset * 100 + value) / jobs.Count;
                        job.File.Status = $"Converting · {value:0}%";
                    }
                });
                try
                {
                    lastOutput = await Engine.Convert(job.File.Path, job.File.Track, profile, job.Target,
                        progress, cancel.Token);
                    job.File.Status = $"Saved → {Path.GetFileName(lastOutput)}";
                    completed++;
                }
                catch (OperationCanceledException) { job.File.Status = "Cancelled"; break; }
                catch (Exception ex) { job.File.Status = ex.Message; failed++; }
                Progress.Value = (completed + failed) * 100.0 / jobs.Count;
            }
        }
        finally
        {
            conversion = null;
            SetBusy(false);
            RevealButton.IsEnabled = lastOutput is not null;
            int skipped = files.Count - jobs.Count;
            Footer.Text = $"{(cancel.IsCancellationRequested ? "Cancelled · " : "")}{completed} saved · {failed} failed · {skipped} skipped";
        }
    }

    private void CancelConversion(object sender, RoutedEventArgs e) => conversion?.Cancel();
    private void WindowClosing(object sender, CancelEventArgs e)
    {
        if (!busy) return;
        e.Cancel = true;
        conversion?.Cancel();
    }

    private void RevealOutput(object sender, RoutedEventArgs e)
    {
        if (lastOutput is null) return;
        try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(lastOutput)!) { UseShellExecute = true }); }
        catch (Exception ex) { Footer.Text = ex.Message; }
    }
}






