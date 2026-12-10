using System.Windows;
using System.Windows.Input;
using MovieManager.Desktop.Services;
using MovieManager.Desktop.Views;
using MovieManager.Localization;
using MovieManager.Modules.Movies.Views;
using MovieManager.Modules.Movies.Services;
using MovieManager.Modules.Media.Views;
using System.IO;
using MovieManager.Modules.Movies.Models;

namespace MovieManager.Desktop.Views;

public partial class CinemaCopilotWindow : Window
{
    private readonly CinemaCopilotService _service = new();
    private readonly PersianVoiceAssistantService _voice = new();
    private CancellationTokenSource? _requestCts;
    private CancellationTokenSource? _speechCts;
    private bool _voiceRecording;
    private readonly CinemaDiscoveryService _discovery = new();
    private IReadOnlyList<CinemaDiscoveryCard> _currentCards = [];
    private int? _sharedProfileOneId;
    private int? _sharedProfileTwoId;

    public CinemaCopilotWindow()
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += async (_, _) =>
        {
            MovieManager.Localization.LocalizationRuntime.Localize(this);
            await LoadCompanionProfilesAsync();
        };
        Closed += (_, _) =>
        {
            _requestCts?.Cancel(); _requestCts?.Dispose();
            _speechCts?.Cancel(); _speechCts?.Dispose();
            _voice.Dispose();
        };
        StatusText.Text = LocalizationService.Current.TranslateText("Local catalogue search is ready.");
    }

    private async void Ask_Click(object sender, RoutedEventArgs e) => await AskAsync();

    private async Task AskPresetAsync(string prompt)
    {
        QuestionBox.Text = prompt;
        await AskAsync();
    }

    private async void QuickMystery_Click(object sender, RoutedEventArgs e) =>
        await AskPresetAsync("امشب یک فیلم معمایی زیر دو ساعت از فیلم‌های تماشای‌نشده آرشیوم پیشنهاد بده و دلیل انتخابت را بگو.");

    private async void QuickFamily_Click(object sender, RoutedEventArgs e) =>
        await AskPresetAsync("یک فیلم شاد و خانوادگی از آرشیو تماشای‌نشده‌ام پیشنهاد بده؛ بدون اسپویل.");

    private async void QuickSciFi_Click(object sender, RoutedEventArgs e) =>
        await AskPresetAsync("یک فیلم علمی‌تخیلی با ایده ذهن‌درگیرکننده از آرشیوم پیشنهاد بده؛ پایان داستان را لو نده.");

    private async void QuickFavorites_Click(object sender, RoutedEventArgs e) =>
        await AskPresetAsync("با توجه به فیلم‌های محبوب و امتیازهایی که داده‌ام، فیلم بعدی من را از آرشیو تماشای‌نشده پیشنهاد بده.");

    private async void AddSelectedToQueue_Click(object sender, RoutedEventArgs e)
    {
        if (MatchesList.SelectedItem is not CinemaSemanticResult selected)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Select a movie from Suggested matches first.");
            return;
        }
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue || profileId.Value <= 0)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Select an active profile before adding to the queue.");
            return;
        }
        try
        {
            var queueService = new MovieManager.Modules.Media.Services.GlobalPlaybackQueueService();
            var queue = await queueService.LoadAsync(profileId.Value);
            if (queue.Items.Any(x => !x.IsEpisode && x.ItemId == selected.MovieId))
            {
                StatusText.Text = LocalizationService.Current.TranslateText("This title is already in your global queue.");
                return;
            }
            await queueService.AddAsync(queue, selected.MovieId, false, selected.Title);
            StatusText.Text = LocalizationService.Current.TranslateText("Added to global playback queue.");
        }
        catch (Exception ex)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Could not add the selected title to the queue: ") + ex.Message;
        }
    }

    private async void StartVoice_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync();
            if (!settings.PersianVoiceAssistantEnabled)
                throw new InvalidOperationException(LocalizationService.Current.TranslateText("Persian voice assistant is disabled in Settings."));
            if (string.IsNullOrWhiteSpace(settings.WhisperModelPath) || !File.Exists(settings.WhisperModelPath))
                throw new FileNotFoundException(LocalizationService.Current.TranslateText("Select the multilingual Whisper model in Settings first."), settings.WhisperModelPath);
            _voice.StartRecording();
            _voiceRecording = true;
            StartVoiceButton.IsEnabled = false;
            StopVoiceButton.IsEnabled = true;
            StatusText.Text = LocalizationService.Current.TranslateText("Recording Persian audio. Speak, then choose Stop & Send.");
        }
        catch (Exception ex)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Could not start recording: ") + ex.Message;
        }
    }

    private async void StopVoice_Click(object sender, RoutedEventArgs e)
    {
        if (!_voiceRecording) return;
        StartVoiceButton.IsEnabled = false;
        StopVoiceButton.IsEnabled = false;
        StatusText.Text = LocalizationService.Current.TranslateText("Transcribing Persian speech locally...");
        try
        {
            var settings = await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var transcript = await _voice.StopAndTranscribeAsync(settings.WhisperCliPath, settings.WhisperModelPath, cts.Token);
            QuestionBox.Text = transcript;
            _voiceRecording = false;
            await AskAsync(forcePersian: true, speakResponse: true);
        }
        catch (Exception ex)
        {
            _voiceRecording = false;
            StatusText.Text = LocalizationService.Current.TranslateText("Speech recognition failed: ") + ex.Message;
        }
        finally
        {
            StartVoiceButton.IsEnabled = true;
            StopVoiceButton.IsEnabled = false;
        }
    }

    private async void SpeakAnswer_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AnswerText.Text)) return;
        try
        {
            var settings = await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync();
            if (!settings.PersianVoiceAssistantEnabled)
                throw new InvalidOperationException(LocalizationService.Current.TranslateText("Persian voice assistant is disabled in Settings."));
            await SpeakPersianResponseAsync(AnswerText.Text, settings, CancellationToken.None);
            StatusText.Text = LocalizationService.Current.TranslateText("Persian speech response played.");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Persian speech stopped.");
        }
        catch (Exception ex)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Could not play Persian speech: ") + ex.Message;
        }
    }

    private void StopSpeech_Click(object sender, RoutedEventArgs e)
    {
        _speechCts?.Cancel();
        StatusText.Text = LocalizationService.Current.TranslateText("Stopping Persian speech...");
    }

    private async Task SpeakPersianResponseAsync(string text, MovieManager.Modules.Settings.Models.AppSettings settings,
        CancellationToken requestToken)
    {
        _speechCts?.Cancel();
        var speechCts = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
        _speechCts = speechCts;
        StopSpeechButton.IsEnabled = true;
        try
        {
            await _voice.SpeakPersianAsync(text, settings.PiperExecutablePath,
                settings.PersianPiperModelPath, speechCts.Token);
        }
        finally
        {
            speechCts.Dispose();
            if (ReferenceEquals(_speechCts, speechCts))
            {
                _speechCts = null;
                StopSpeechButton.IsEnabled = false;
            }
        }
    }

    private async void QuestionBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            await AskAsync();
        }
    }

    private async Task AskAsync(bool forcePersian = false, bool speakResponse = false)
    {
        var question = QuestionBox.Text.Trim();
        if (question.Length < 2)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Enter a question with at least two characters.");
            return;
        }

        _requestCts?.Cancel();
        _requestCts?.Dispose();
        _requestCts = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var token = _requestCts.Token;
        AskButton.IsEnabled = false;
        QuestionBox.IsEnabled = false;
        StatusText.Text = LocalizationService.Current.TranslateText("Searching your local library...");
        AnswerText.Text = string.Empty;
        MatchesList.ItemsSource = null;
        try
        {
            var responseLanguage = forcePersian ? "fa" : LocalizationService.Current.Language;
            var reply = await _service.AskAsync(question, responseLanguage,
                MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id, token);
            AnswerText.Text = reply.Answer;
            MatchesList.ItemsSource = reply.Matches;
            _currentCards = await _discovery.EnrichAsync(reply.Matches, token);
            PosterGallery.ItemsSource = _currentCards;
            StatusText.Text = reply.UsedAi
                ? LocalizationService.Current.TranslateText("AI response grounded in local catalogue matches.")
                : LocalizationService.Current.TranslateText("Local-only response. Configure Ollama for conversational answers.");
            if (speakResponse)
            {
                var settings = await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync();
                try { await SpeakPersianResponseAsync(reply.Answer, settings, token); }
                catch (OperationCanceledException) { StatusText.Text = LocalizationService.Current.TranslateText("Persian speech stopped."); }
                catch (Exception voiceError) { StatusText.Text += " · " + LocalizationService.Current.TranslateText("Text response is ready, but Persian speech is not configured: ") + voiceError.Message; }
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("The request was cancelled or timed out.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Cinema Copilot request failed: {ex}");
            StatusText.Text = LocalizationService.Current.TranslateText("Could not complete the request.");
        }
        finally
        {
            AskButton.IsEnabled = true;
            QuestionBox.IsEnabled = true;
            QuestionBox.Focus();
        }
    }

    private async Task LoadCompanionProfilesAsync()
    {
        try
        {
            var profiles = await new MovieRecommendationService().GetProfilesAsync();
            SecondProfileBox.ItemsSource = profiles;
            var activeId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
            SecondProfileBox.SelectedItem = profiles.FirstOrDefault(x => x.Id != activeId);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Could not load companion profiles: {ex.Message}"); }
    }

    private void CompareSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = MatchesList.SelectedItems.Cast<CinemaSemanticResult>().Take(4).ToList();
        if (selected.Count < 2)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Select at least two titles to compare.");
            return;
        }
        var cards = _currentCards.Where(x => selected.Any(y => y.MovieId == x.MovieId)).ToList();
        _currentCards = cards;
        PosterGallery.ItemsSource = _currentCards;
        AnswerText.Text = string.Join(Environment.NewLine + Environment.NewLine, cards.Select(x =>
            $"{x.Title} ({x.Year?.ToString() ?? "—"})\n{x.RuntimeMinutes?.ToString() + " min" ?? "Runtime unknown"} · {x.Genres}\n" +
            $"{LocalizationService.Current.TranslateText("Rating")}: {x.Rating?.ToString("0.0") ?? "—"} · {x.MatchScore:0}%\n{x.Overview ?? LocalizationService.Current.TranslateText("No synopsis available.")}"));
        StatusText.Text = LocalizationService.Current.TranslateText("Side-by-side comparison is ready. Up to four titles are supported.");
    }

    private void FindTrailer_Click(object sender, RoutedEventArgs e)
    {
        var selected = MatchesList.SelectedItems.Cast<CinemaSemanticResult>().FirstOrDefault();
        if (selected is null)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Select a title first to find its trailer.");
            return;
        }
        try { new TrailerPlayerWindow(selected.Title) { Owner = this }.ShowDialog(); }
        catch (Exception ex) { StatusText.Text = LocalizationService.Current.TranslateText("Could not open trailer search: ") + ex.Message; }
    }

    private async void SurpriseMe_Click(object sender, RoutedEventArgs e)
    {
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue) { StatusText.Text = LocalizationService.Current.TranslateText("Select an active profile first."); return; }
        try
        {
            var cards = await _discovery.GetPersonalizedAsync(profileId.Value, 40);
            if (cards.Count == 0) { StatusText.Text = LocalizationService.Current.TranslateText("No unwatched recommendations are available yet."); return; }
            var pool = cards.Take(Math.Min(12, cards.Count)).ToList();
            var chosen = pool[Random.Shared.Next(pool.Count)];
            AnswerText.Text = LocalizationService.Current.TranslateText("Tonight's smart surprise") + Environment.NewLine +
                $"{chosen.Title} ({chosen.Year?.ToString() ?? "—"})\n{chosen.Genres}\n{chosen.MatchScore:0}% · {chosen.MatchReason}\n\n{chosen.Overview}";
            _currentCards = [chosen];
            PosterGallery.ItemsSource = _currentCards;
            StatusText.Text = LocalizationService.Current.TranslateText("Chosen from your highest-ranked unwatched recommendations.");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async void WeekendWatchlist_Click(object sender, RoutedEventArgs e)
    {
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!profileId.HasValue) { StatusText.Text = LocalizationService.Current.TranslateText("Select an active profile first."); return; }
        try
        {
            var picks = await _discovery.GetPersonalizedAsync(profileId.Value, 3);
            if (picks.Count == 0) { StatusText.Text = LocalizationService.Current.TranslateText("No unwatched recommendations are available yet."); return; }
            var planner = new CinemaWatchPlanService();
            var plans = await planner.LoadAsync(profileId.Value);
            var now = DateTime.Now;
            var friday = Enumerable.Range(0, 7).Select(i => now.Date.AddDays(i))
                .FirstOrDefault(d => d.DayOfWeek == DayOfWeek.Friday);
            if (friday == default || friday < now.Date) friday = now.Date.AddDays((5 - (int)now.DayOfWeek + 7) % 7);
            if (friday.AddHours(20) <= now) friday = friday.AddDays(7);
            var slots = new[] { friday.AddHours(20), friday.AddDays(1).AddHours(20), friday.AddDays(2).AddHours(19) };
            var added = 0;
            for (var i = 0; i < Math.Min(3, picks.Count); i++)
            {
                var card = picks[i];
                var start = slots[i];
                if (plans.Any(x => Math.Abs((x.StartLocal - start).TotalMinutes) < 60)) continue;
                plans.Add(new CinemaWatchPlan
                {
                    ProfileId = profileId.Value, Title = card.Title, StartLocal = start,
                    DurationMinutes = card.RuntimeMinutes is > 0 ? card.RuntimeMinutes.Value : 120,
                    Notes = LocalizationService.Current.TranslateText("Suggested by Cinema Copilot weekend watchlist.")
                });
                added++;
            }
            await planner.SaveAsync(profileId.Value, plans);
            AnswerText.Text = LocalizationService.Current.TranslateText("Your weekend watchlist") + Environment.NewLine +
                string.Join(Environment.NewLine, picks.Take(3).Select((x, i) =>
                    $"{slots[i]:ddd dd MMM · HH:mm} — {x.Title} ({x.RuntimeMinutes?.ToString() ?? "?"} min)"));
            StatusText.Text = string.Format(LocalizationService.Current.TranslateText("{0} watch plans added to Cinema Calendar."), added);
            _currentCards = picks.Take(3).ToList();
            PosterGallery.ItemsSource = _currentCards;
        }
        catch (Exception ex) { StatusText.Text = LocalizationService.Current.TranslateText("Could not create weekend watchlist: ") + ex.Message; }
    }

    private async void DuoRecommendations_Click(object sender, RoutedEventArgs e)
    {
        var firstId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        if (!firstId.HasValue || SecondProfileBox.SelectedItem is not MovieManager.Core.Entities.UserProfile second ||
            second.Id == firstId.Value)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Choose a different second profile for a shared movie night.");
            return;
        }
        try
        {
            var service = new MovieRecommendationService();
            var first = await service.GetRecommendationsAsync(firstId.Value, 80);
            var secondList = await service.GetRecommendationsAsync(second.Id, 80);
            var secondById = secondList.ToDictionary(x => x.MovieId);
            var shared = first.Where(x => secondById.ContainsKey(x.MovieId))
                .Select(x => new { First = x, Second = secondById[x.MovieId],
                    Score = (x.Score + secondById[x.MovieId].Score) / 2.0 })
                .OrderByDescending(x => x.Score).Take(8).ToList();
            if (shared.Count == 0)
            {
                SharedMovieVoteBox.ItemsSource = null;
                _sharedProfileOneId = null; _sharedProfileTwoId = null;
                AnswerText.Text = LocalizationService.Current.TranslateText("No shared unwatched movie matches were found for these two profiles yet.");
                _currentCards = [];
                PosterGallery.ItemsSource = null;
                return;
            }
            _sharedProfileOneId = firstId.Value;
            _sharedProfileTwoId = second.Id;
            SharedMovieVoteBox.ItemsSource = shared.Select(x => new CinemaDiscoveryCard
            {
                MovieId = x.First.MovieId, Title = x.First.Title, Year = x.First.Year,
                MatchScore = x.Score, Genres = x.First.Genres ?? ""
            }).ToList();
            SharedMovieVoteBox.SelectedIndex = 0;
            AnswerText.Text = LocalizationService.Current.TranslateText("Shared movie-night picks") + Environment.NewLine +
                string.Join(Environment.NewLine + Environment.NewLine, shared.Select(x =>
                    $"{x.First.Title} ({x.First.Year?.ToString() ?? "—"}) · {x.Score:0}% shared fit\n" +
                    $"{LocalizationService.Current.TranslateText("Profile one")}: {x.First.Score:0}% — {x.First.Reasons}\n" +
                    $"{LocalizationService.Current.TranslateText("Profile two")}: {x.Second.Score:0}% — {x.Second.Reasons}"));
            _currentCards = await _discovery.GetPersonalizedAsync(firstId.Value, 80);
            var sharedIds = shared.Select(x => x.First.MovieId).ToHashSet();
            _currentCards = _currentCards.Where(x => sharedIds.Contains(x.MovieId)).ToList();
            PosterGallery.ItemsSource = _currentCards;
            StatusText.Text = LocalizationService.Current.TranslateText("Shared recommendations are ranked by the average of both profiles' individual scores.");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async Task SaveDuoVoteAsync(bool profileOne, bool approves)
    {
        if (!_sharedProfileOneId.HasValue || !_sharedProfileTwoId.HasValue ||
            SharedMovieVoteBox.SelectedItem is not CinemaDiscoveryCard selected)
        {
            StatusText.Text = LocalizationService.Current.TranslateText("Generate shared movie-night picks and select a title first.");
            return;
        }
        var voter = profileOne ? _sharedProfileOneId.Value : _sharedProfileTwoId.Value;
        try
        {
            await new CinemaDuoVoteService().SaveVoteAsync(_sharedProfileOneId.Value,
                _sharedProfileTwoId.Value, selected.MovieId, voter, approves);
            StatusText.Text = LocalizationService.Current.TranslateText("Shared movie-night vote saved.");
        }
        catch (Exception ex) { StatusText.Text = "Vote could not be saved: " + ex.Message; }
    }

    private async void VoteProfileOne_Click(object sender, RoutedEventArgs e) => await SaveDuoVoteAsync(true, true);
    private async void RejectProfileOne_Click(object sender, RoutedEventArgs e) => await SaveDuoVoteAsync(true, false);
    private async void VoteProfileTwo_Click(object sender, RoutedEventArgs e) => await SaveDuoVoteAsync(false, true);
    private async void RejectProfileTwo_Click(object sender, RoutedEventArgs e) => await SaveDuoVoteAsync(false, false);

    private async Task<bool> CanOpenAsync(string moduleKey)
    {
        var profileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
        var allowed = await new GovernanceService().CanAsync(profileId, moduleKey);
        if (!allowed)
            MovieManager.Localization.LocalizedMessageBox.Show(
                "Your active profile does not have permission to open this section.", "Access denied",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        return allowed;
    }

    private async void OpenPlanner_Click(object sender, RoutedEventArgs e)
    { if (await CanOpenAsync("PersonalArchive")) new PersonalArchiveWindow { Owner = this }.ShowDialog(); }
    private async void OpenUniverse_Click(object sender, RoutedEventArgs e)
    { if (await CanOpenAsync("CinemaArchive")) new CinemaUniverseExplorerWindow { Owner = this }.ShowDialog(); }
    private async void OpenSceneSearch_Click(object sender, RoutedEventArgs e)
    { if (await CanOpenAsync("PersonalArchive")) new SceneImageSearchWindow { Owner = this }.ShowDialog(); }
    private async void OpenIntelligence_Click(object sender, RoutedEventArgs e)
    { if (await CanOpenAsync("CinemaArchive")) new CinemaIntelligenceWindow { Owner = this }.ShowDialog(); }
    private async void OpenArchiveStudio_Click(object sender, RoutedEventArgs e)
    { if (await CanOpenAsync("CinemaArchive")) new CinemaArchiveSuiteWindow { Owner = this }.ShowDialog(); }
    private async void OpenOperations_Click(object sender, RoutedEventArgs e)
    { if (await CanOpenAsync("PersonalArchive")) new CinemaOperationsWindow { Owner = this }.ShowDialog(); }
    private async void OpenEcosystem_Click(object sender, RoutedEventArgs e)
    { if (await CanOpenAsync("CinemaEcosystem")) new CinemaEcosystemWindow { Owner = this }.ShowDialog(); }
}
