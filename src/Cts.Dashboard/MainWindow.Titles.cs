using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Cts.Core;
using Cts.VMix;

namespace Cts.Dashboard;

/// <summary>A title input in vMix; Fields is empty until it has been loaded from vMix.</summary>
public sealed record TitleChoice(string Key, string Name, IReadOnlyList<string> Fields);

public partial class MainWindow
{
    private void ShowTitleSettings(TitleSettings s)
    {
        TitlesOn.IsChecked = s.Enabled;
        OverlayBox.ItemsSource = new[] { 1, 2, 3, 4 };
        OverlayBox.SelectedItem = s.Overlay;
        DelayBox.Text = s.DelaySeconds.ToString(CultureInfo.InvariantCulture);
        ShowBox.Text = s.ShowSeconds.ToString(CultureInfo.InvariantCulture);
        BeforeEndBox.Text = s.BeforeEndSeconds.ToString(CultureInfo.InvariantCulture);
        LineupEveryBox.Text = s.LineupEveryMinutes.ToString(CultureInfo.InvariantCulture);

        // Show what was saved even while vMix is closed.
        var saved = new List<TitleChoice>();
        if (s.Input is not null)
            saved.Add(new TitleChoice(s.Input, "Saved design", Fields(s.NowField, s.NextField)));
        if (s.LineupInput is not null && s.LineupInput != s.Input)
            saved.Add(new TitleChoice(s.LineupInput, "Saved list design", Fields(s.LineupField)));
        Offer(saved, s);
    }

    private static List<string> Fields(params string?[] names) => names.OfType<string>().Distinct().ToList();

    private void Offer(List<TitleChoice> choices, TitleSettings s)
    {
        TitleInputBox.ItemsSource = choices;
        LineupInputBox.ItemsSource = choices;
        TitleInputBox.SelectedItem = choices.FirstOrDefault(c => c.Key == s.Input);
        LineupInputBox.SelectedItem = choices.FirstOrDefault(c => c.Key == s.LineupInput);
        NowFieldBox.SelectedItem = s.NowField;
        NextFieldBox.SelectedItem = s.NextField;
        LineupFieldBox.SelectedItem = s.LineupField;
    }

    private void TitleInput_Changed(object sender, SelectionChangedEventArgs e)
    {
        var fields = (TitleInputBox.SelectedItem as TitleChoice)?.Fields;
        NowFieldBox.ItemsSource = fields;
        NextFieldBox.ItemsSource = fields;
    }

    private void LineupInput_Changed(object sender, SelectionChangedEventArgs e) =>
        LineupFieldBox.ItemsSource = (LineupInputBox.SelectedItem as TitleChoice)?.Fields;

    private async void LoadTitles_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var current = ReadTitleSettings();
            var state = await VMixClient.ForHost(VMixHost.Text.Trim()).GetStateAsync();
            var choices = state.Inputs.Where(i => i.TextFields.Count > 0)
                .Select(i => new TitleChoice(i.Key, $"{i.Number}. {i.Title}", i.TextFields)).ToList();
            if (current is not null) Offer(choices, current);
            MessageBox.Show(this, choices.Count == 0
                ? "Connected to vMix, but it has no title inputs. Add a title in vMix first."
                : $"Connected to vMix. Found {choices.Count} title design(s).", Title);
        }
        catch (Exception ex) when (ex is VMixException or UriFormatException)
        {
            MessageBox.Show(this, "Could not reach vMix. Check that it is open and Web Controller is on.\n\n" + ex.Message, Title);
        }
    }

    private TitleSettings? ReadTitleSettings()
    {
        if (!int.TryParse(DelayBox.Text, out var delay) || delay < 0 ||
            !int.TryParse(ShowBox.Text, out var show) || show <= 0 ||
            !int.TryParse(BeforeEndBox.Text, out var beforeEnd) || beforeEnd < 0 ||
            !int.TryParse(LineupEveryBox.Text, out var every) || every < 0)
        {
            MessageBox.Show(this, "The title times must be whole numbers, and the time on screen at least 1 second.", Title);
            return null;
        }

        return new TitleSettings
        {
            Enabled = TitlesOn.IsChecked == true,
            Input = (TitleInputBox.SelectedItem as TitleChoice)?.Key,
            NowField = NowFieldBox.SelectedItem as string,
            NextField = NextFieldBox.SelectedItem as string,
            Overlay = OverlayBox.SelectedItem as int? ?? 1,
            DelaySeconds = delay,
            ShowSeconds = show,
            BeforeEndSeconds = beforeEnd,
            LineupInput = (LineupInputBox.SelectedItem as TitleChoice)?.Key,
            LineupField = LineupFieldBox.SelectedItem as string,
            LineupEveryMinutes = every
        };
    }

    private void SaveTitles_Click(object sender, RoutedEventArgs e)
    {
        var settings = ReadTitleSettings();
        var doc = settings is null ? null : Reload();
        if (doc is null) return;
        doc.Titles = settings;
        Save(doc);
    }

    private async void TestTitle_Click(object sender, RoutedEventArgs e)
    {
        var s = ReadTitleSettings();
        if (s is null) return;
        if (s.Input is null) { MessageBox.Show(this, "Choose a title design first.", Title); return; }
        try
        {
            var client = VMixClient.ForHost(VMixHost.Text.Trim());
            if (s.NowField is not null) await client.SetTextAsync(s.Input, s.NowField, "Test programme");
            if (s.NextField is not null) await client.SetTextAsync(s.Input, s.NextField, "20:00  Next programme");
            await client.OverlayInAsync(s.Overlay, s.Input);
            await Task.Delay(TimeSpan.FromSeconds(5));
            await client.OverlayOutAsync(s.Overlay);
        }
        catch (Exception ex) when (ex is VMixException or UriFormatException)
        {
            MessageBox.Show(this, "The test failed: " + ex.Message, Title);
        }
    }
}
