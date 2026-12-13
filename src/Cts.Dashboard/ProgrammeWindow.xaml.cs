using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Cts.Core;

namespace Cts.Dashboard;

public partial class ProgrammeWindow : Window
{
    private readonly ScheduleDocument _doc;
    private readonly ScheduleResolver _resolver;
    private readonly ScheduleEntry? _existing;

    public ScheduleEntry? Result { get; private set; }

    public ProgrammeWindow(ScheduleDocument doc, ScheduleResolver resolver, ScheduleEntry? existing,
        TimeOnly? suggestedStart = null, DateOnly? suggestedDate = null)
    {
        _doc = doc;
        _resolver = resolver;
        _existing = existing;
        InitializeComponent();

        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            DaysPanel.Children.Add(new CheckBox
            {
                Content = day.ToString()[..3], Tag = day, Margin = new Thickness(0, 0, 10, 0),
                IsChecked = existing?.Days.Contains(day) == true
            });
        }

        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, resolver.TimeZone);
        var videos = doc.Media.OrderBy(m => m.Title).ToList();
        VideoBox.ItemsSource = videos;
        VideoBox.SelectedItem = videos.FirstOrDefault(m => m.Id == existing?.MediaId);
        DateBox.SelectedDate = (existing?.Date ?? suggestedDate)?.ToDateTime(TimeOnly.MinValue) ?? now.Date;
        StartBox.Text = (existing?.StartTime ?? suggestedStart)?.ToString("HH:mm:ss") ?? now.AddMinutes(5).ToString("HH:mm", CultureInfo.InvariantCulture);
        RepeatBox.SelectedIndex = (int)(existing?.Recurrence ?? RecurrenceKind.Once);
        if (existing is not null)
        {
            TitleBox.Text = existing.Title;
            LengthBox.Text = TimeSpan.FromSeconds(existing.DurationSeconds).ToString(@"hh\:mm\:ss");
        }
    }

    private void Video_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (VideoBox.SelectedItem is not MediaItem video) return;
        // Keep what is already saved when the window first opens on an existing programme.
        if (_existing is not null && e.RemovedItems.Count == 0) return;
        TitleBox.Text = video.Title;
        LengthBox.Text = video.DurationSeconds > 0 ? TimeSpan.FromSeconds(video.DurationSeconds).ToString(@"hh\:mm\:ss") : "";
    }

    private void Repeat_Changed(object sender, SelectionChangedEventArgs e)
    {
        var kind = (RecurrenceKind)RepeatBox.SelectedIndex;
        DateBox.Visibility = kind == RecurrenceKind.Once ? Visibility.Visible : Visibility.Collapsed;
        DaysPanel.Visibility = kind == RecurrenceKind.Weekly ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (VideoBox.SelectedItem is not MediaItem video) { Warn("Choose a video."); return; }
        if (!TimeOnly.TryParse(StartBox.Text, CultureInfo.InvariantCulture, out var start)) { Warn("Enter the start time like 19:30."); return; }
        if (!TimeSpan.TryParseExact(LengthBox.Text.Trim(), @"h\:mm\:ss", CultureInfo.InvariantCulture, out var length) || length <= TimeSpan.Zero)
        {
            Warn("Enter the length like 0:30:00 (30 minutes).");
            return;
        }

        var kind = (RecurrenceKind)RepeatBox.SelectedIndex;
        var days = DaysPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (DayOfWeek)c.Tag).ToArray();
        if (kind == RecurrenceKind.Weekly && days.Length == 0) { Warn("Tick at least one day."); return; }
        if (kind == RecurrenceKind.Once && DateBox.SelectedDate is null) { Warn("Choose a date."); return; }

        var entry = (_existing ?? new ScheduleEntry { Id = Guid.NewGuid().ToString("N"), Title = "" }) with
        {
            Title = string.IsNullOrWhiteSpace(TitleBox.Text) ? video.Title : TitleBox.Text.Trim(),
            MediaId = video.Id,
            StartTime = start,
            DurationSeconds = (int)length.TotalSeconds,
            Recurrence = kind,
            Date = kind == RecurrenceKind.Once ? DateOnly.FromDateTime(DateBox.SelectedDate!.Value) : null,
            Days = kind == RecurrenceKind.Weekly ? days : Array.Empty<DayOfWeek>()
        };

        var clashes = _doc.OverlapsWith(entry, _resolver, DateTimeOffset.UtcNow);
        if (clashes.Count > 0 && MessageBox.Show(this,
                $"This overlaps with: {string.Join(", ", clashes)}. Save anyway?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;

        Result = entry;
        DialogResult = true;
    }

    private void Warn(string message) => MessageBox.Show(this, message, Title);
}
