using System.Globalization;
using System.Windows;
using Cts.Core;

namespace Cts.Dashboard;

public partial class BlockWindow : Window
{
    private readonly ScheduleDocument _doc;
    private readonly ScheduleResolver _resolver;

    public IReadOnlyList<ScheduleEntry> Results { get; private set; } = Array.Empty<ScheduleEntry>();

    public BlockWindow(ScheduleDocument doc, ScheduleResolver resolver)
    {
        _doc = doc;
        _resolver = resolver;
        InitializeComponent();
        VideoList.ItemsSource = doc.Media.OrderBy(m => m.Title).ToList();
        StartBox.Text = "06:00";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var videos = VideoList.SelectedItems.Cast<MediaItem>().ToList();
        if (videos.Count == 0) { Warn("Choose at least one video."); return; }
        if (!TimeOnly.TryParse(StartBox.Text, CultureInfo.InvariantCulture, out var start)) { Warn("Enter the start time like 06:00."); return; }

        var daily = DailyBox.IsChecked == true;
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _resolver.TimeZone);
        // A one-off block whose start time has already passed today is meant for tomorrow.
        var date = DateOnly.FromDateTime(now.DateTime);
        if (start < TimeOnly.FromDateTime(now.DateTime)) date = date.AddDays(1);

        IReadOnlyList<ScheduleEntry> entries;
        try
        {
            entries = ScheduleDocument.BackToBack(new ScheduleEntry
            {
                Id = "new", Title = "new", StartTime = start,
                Recurrence = daily ? RecurrenceKind.Daily : RecurrenceKind.Once,
                Date = daily ? null : date
            }, videos);
        }
        catch (ArgumentException ex) { Warn(ex.Message); return; }

        var clashes = entries.SelectMany(x => _doc.OverlapsWith(x, _resolver, DateTimeOffset.UtcNow)).Distinct().ToList();
        if (clashes.Count > 0 && MessageBox.Show(this,
                $"This overlaps with: {string.Join(", ", clashes.Take(5))}. Save anyway?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;

        Results = entries;
        DialogResult = true;
    }

    private void Warn(string message) => MessageBox.Show(this, message, Title);
}
