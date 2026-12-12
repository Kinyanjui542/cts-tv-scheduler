using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Cts.Core;
using Microsoft.Win32;

namespace Cts.Dashboard;

public sealed record ProgrammeRow(string Id, string Start, string Title, string Video, string Length, string Repeats);
public sealed record VideoRow(string Id, string Title, string Length, string Path);

public partial class MainWindow : Window
{
    private readonly string _dataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CtsTvScheduler");
    private readonly ScheduleResolver _resolver = new();

    private string SchedulePath => Path.Combine(_dataDir, "schedule.json");

    public MainWindow()
    {
        InitializeComponent();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => RefreshStatus();
        timer.Start();
        RefreshStatus();
        Reload();
    }

    /// <summary>Reads the file fresh so a change made elsewhere is not overwritten.</summary>
    private ScheduleDocument? Reload()
    {
        try
        {
            var doc = ScheduleDocument.Load(SchedulePath);
            var videos = doc.Media.ToDictionary(m => m.Id, m => m.Title);
            ProgrammeGrid.ItemsSource = doc.Entries.OrderBy(e => e.StartTime).Select(e => new ProgrammeRow(
                e.Id, e.StartTime.ToString("HH:mm:ss"), e.Title,
                e.MediaId is not null && videos.TryGetValue(e.MediaId, out var v) ? v : "(missing)",
                Format(e.DurationSeconds), Describe(e))).ToList();
            VideoGrid.ItemsSource = doc.Media.OrderBy(m => m.Title)
                .Select(m => new VideoRow(m.Id, m.Id == doc.FillerMediaId ? m.Title + "  (filler)" : m.Title, Format(m.DurationSeconds), m.Path)).ToList();
            ErrorText.Text = "";
            return doc;
        }
        catch (Exception ex) when (ex is ScheduleFileException or IOException or UnauthorizedAccessException)
        {
            ErrorText.Text = ex.Message;
            return null;
        }
    }

    private void Save(ScheduleDocument doc)
    {
        try { doc.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not save the schedule: " + ex.Message, Title);
        }
        Reload();
    }

    private static string Format(int seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss");

    private static string Describe(ScheduleEntry e) => e.Recurrence switch
    {
        RecurrenceKind.Daily => "Every day",
        RecurrenceKind.Weekly => string.Join(", ", e.Days.Select(d => d.ToString()[..3])),
        _ => "Once, " + e.Date?.ToString("d MMM yyyy")
    };

    private void AddProgramme_Click(object sender, RoutedEventArgs e) => EditProgramme(null);

    private void EditProgramme_Click(object sender, RoutedEventArgs e)
    {
        if (ProgrammeGrid.SelectedItem is ProgrammeRow row) EditProgramme(row.Id);
    }

    private void EditProgramme(string? id)
    {
        var doc = Reload();
        if (doc is null) return;
        if (doc.Media.Count == 0)
        {
            MessageBox.Show(this, "Add a video first, on the Videos tab.", Title);
            return;
        }

        var window = new ProgrammeWindow(doc, _resolver, doc.Entries.FirstOrDefault(x => x.Id == id)) { Owner = this };
        if (window.ShowDialog() != true || window.Result is null) return;
        doc.Put(window.Result);
        Save(doc);
    }

    private void DeleteProgramme_Click(object sender, RoutedEventArgs e)
    {
        if (ProgrammeGrid.SelectedItem is not ProgrammeRow row) return;
        if (MessageBox.Show(this, $"Delete '{row.Title}'?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        var doc = Reload();
        if (doc is null) return;
        doc.RemoveEntry(row.Id);
        Save(doc);
    }

    private async void AddVideos_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Video files|*.mp4;*.mov;*.mkv;*.avi;*.wmv;*.mpg|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        var added = new List<MediaItem>();
        foreach (var file in dialog.FileNames)
        {
            // A length of 0 means Windows could not read it; it is typed in when scheduling.
            var seconds = await ReadSecondsAsync(file);
            added.Add(new MediaItem(Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(file), file, seconds));
        }

        var doc = Reload();
        if (doc is null) return;
        foreach (var item in added.Where(a => doc.Media.All(m => m.Path != a.Path))) doc.Put(item);
        Save(doc);
    }

    private void UseFiller_Click(object sender, RoutedEventArgs e)
    {
        if (VideoGrid.SelectedItem is not VideoRow row) return;
        var doc = Reload();
        if (doc is null) return;
        doc.FillerMediaId = doc.FillerMediaId == row.Id ? null : row.Id; // click again to clear
        Save(doc);
    }

    private void AddBlock_Click(object sender, RoutedEventArgs e)
    {
        var doc = Reload();
        if (doc is null) return;
        var window = new BlockWindow(doc, _resolver) { Owner = this };
        if (window.ShowDialog() != true) return;
        foreach (var entry in window.Results) doc.Put(entry);
        Save(doc);
    }

    private static async Task<int> ReadSecondsAsync(string file)
    {
        var player = new MediaPlayer();
        var done = new TaskCompletionSource<int>();
        player.MediaOpened += (_, _) => done.TrySetResult(
            player.NaturalDuration.HasTimeSpan ? (int)Math.Ceiling(player.NaturalDuration.TimeSpan.TotalSeconds) : 0);
        player.MediaFailed += (_, _) => done.TrySetResult(0);
        player.Open(new Uri(file));
        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        player.Close();
        return finished == done.Task ? done.Task.Result : 0;
    }

    private void RemoveVideo_Click(object sender, RoutedEventArgs e)
    {
        if (VideoGrid.SelectedItem is not VideoRow row) return;
        var doc = Reload();
        if (doc is null) return;
        if (!doc.RemoveMedia(row.Id))
        {
            MessageBox.Show(this, "A programme still uses this video. Delete or change that programme first.", Title);
            return;
        }
        Save(doc);
    }

    private void StartScheduler_Click(object sender, RoutedEventArgs e)
    {
        var engine = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "CtsEngine.exe"));
        if (!File.Exists(engine))
        {
            MessageBox.Show(this, "CtsEngine.exe was not found. Keep the Dashboard folder inside the CtsTvScheduler folder.", Title);
            return;
        }
        Process.Start(new ProcessStartInfo(engine) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(engine) });
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        var running = Process.GetProcessesByName("CtsEngine").Length > 0;
        EngineText.Text = running ? "Scheduler is running" : "Scheduler is NOT running";
        StartButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        NowText.Text = "Now: -";
        NextText.Text = "Next: -";
        if (!running) return;

        try
        {
            var json = File.ReadAllText(Path.Combine(_dataDir, "nowplaying.json"));
            var info = JsonSerializer.Deserialize<NowPlayingInfo>(json);
            if (info?.Now is { } now) NowText.Text = "Now: " + now.Title;
            if (info?.Next is { } next) NextText.Text = $"Next: {next.Title} at {DateTimeOffset.Parse(next.Start):HH:mm}";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or FormatException) { }
    }
}
