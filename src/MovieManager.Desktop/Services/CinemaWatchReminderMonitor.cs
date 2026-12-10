using System.Windows;
using System.Windows.Threading;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Services;

/// <summary>Runs reminders at application scope so closing the calendar does not silence scheduled alerts.</summary>
public sealed class CinemaWatchReminderMonitor : IDisposable
{
    private readonly CinemaWatchPlanService _service = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool _checking;

    public CinemaWatchReminderMonitor()
    {
        _timer.Tick += async (_, _) => await CheckNowAsync();
    }

    public void Start()
    {
        _timer.Start();
        _ = CheckNowAsync();
    }

    public async Task CheckNowAsync()
    {
        if (_checking) return;
        var profileId = ActiveProfileContext.Current?.Id ?? 0;
        if (profileId <= 0) return;
        _checking = true;
        try
        {
            var plans = await _service.LoadAsync(profileId);
            var now = DateTime.Now;
            var due = plans.Where(x => !x.ReminderSent && x.ReminderMinutes > 0 &&
                now >= x.StartLocal.AddMinutes(-x.ReminderMinutes) && now <= x.StartLocal.AddMinutes(2)).ToList();
            if (due.Count == 0) return;
            foreach (var plan in due) plan.ReminderSent = true;
            await _service.SaveAsync(profileId, plans);
            foreach (var plan in due)
                MovieManager.Localization.LocalizedMessageBox.Show(
                    string.Format(MovieManager.Localization.LocalizationService.Current.TranslateText(
                        "Your planned watch session starts at {0}: {1}"),
                        plan.StartLocal.ToString("HH:mm"), plan.Title),
                    MovieManager.Localization.LocalizationService.Current.TranslateText("Cinema reminder"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch
        {
            // Reminder polling is best-effort and must never interrupt normal application use.
        }
        finally { _checking = false; }
    }

    public void Dispose() => _timer.Stop();
}
