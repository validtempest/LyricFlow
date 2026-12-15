using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LyricFlow.Models;
using LyricFlow.Services;

namespace LyricFlow;

public partial class MainWindow : Window
{
    private readonly SpotifyDetectionService _spotifyService = new();
    private readonly LyricsService _lyricsService = new();
    private readonly LrcParser _lrcParser = new();

    private readonly DispatcherTimer _detectionTimer = new();
    private readonly DispatcherTimer _playbackTimer = new();
    private readonly Stopwatch _positionClock = new();
    private readonly Stopwatch _frameClock = new();

    private bool _isChecking;
    private bool _isSearchingLyrics;
    private bool _isTrackPlaying;
    private bool _isScrollAnimating;

    private string _currentTrackKey = "";
    private string _playbackStatus = "Paused";

    private List<LyricLine> _lyricLines = new();
    private readonly List<TextBlock> _lyricTextBlocks = new();
    private readonly List<List<List<Run>>> _lyricCharacterRuns = new();
    private readonly ObservableCollection<TrackInfo> _historyTracks = new();
    private readonly ScaleTransform _albumArtScale = new();

    private bool _animationsEnabled = true;
    private bool _centerActiveLyrics = true;
    private TimeSpan _currentPosition = TimeSpan.Zero;
    private TimeSpan _positionAtLastSync = TimeSpan.Zero;
    private TimeSpan _currentDuration = TimeSpan.Zero;
    private TimeSpan _lastFrameTime = TimeSpan.Zero;
    private int _activeLyricIndex = -1;
    private int _activeWordLineIndex = -1;
    private int _activeWordIndex = -1;
    private double _scrollCurrentOffset;
    private double _scrollTargetOffset;
    private string _artworkTrackKey = "";

    public MainWindow()
    {
        InitializeComponent();

        AnimationsCheckBox.IsChecked = true;
        CenterLyricsCheckBox.IsChecked = true;
        AlbumArtImage.RenderTransform = _albumArtScale;
        AlbumArtImage.RenderTransformOrigin = new Point(0.5, 0.5);
        HistoryTrackList.ItemsSource = _historyTracks;
        LyricsScrollViewer.SizeChanged += LyricsScrollViewer_SizeChanged;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        ShowPage("NowPlaying");
    }

    private async void MainWindow_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        _detectionTimer.Interval = TimeSpan.FromSeconds(1);
        _detectionTimer.Tick += DetectionTimer_Tick;

        _playbackTimer.Interval = TimeSpan.FromMilliseconds(100);
        _playbackTimer.Tick += PlaybackTimer_Tick;

        _frameClock.Start();
        CompositionTarget.Rendering += CompositionTarget_Rendering;

        LyricsStatusText.Text = "Waiting for a song";

        ShowMessage("Waiting for Spotify...");

        try
        {
            await _spotifyService.InitializeAsync();
            _detectionTimer.Start();
            _playbackTimer.Start();

            await CheckSpotifyAsync();
        }
        catch (Exception ex)
        {
            SpotifyStatusText.Text = "Detection unavailable";
            PlaybackStatusText.Text = ex.Message;
        }
    }

    private async void DetectionTimer_Tick(
        object? sender,
        EventArgs e)
    {
        await CheckSpotifyAsync();
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        UpdatePlaybackPosition();
    }

    private void CompositionTarget_Rendering(object? sender, EventArgs e)
    {
        TimeSpan now = _frameClock.Elapsed;
        double dt = Math.Clamp((now - _lastFrameTime).TotalSeconds, 0.001, 0.05);
        _lastFrameTime = now;

        if (_isTrackPlaying && _lyricLines.Count > 0)
        {
            UpdatePositionFromClock();
            UpdateActiveLyric();
        }

        if (_isScrollAnimating)
        {
            StepScrollAnimation(dt);
        }
    }

    private void NowPlayingButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("NowPlaying");
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("Search");
        SearchTitleTextBox.Focus();
    }

    private void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateHistoryStatus();
        ShowPage("History");
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("Settings");
    }

    private void ShowPage(string page)
    {
        NowPlayingPage.Visibility = page == "NowPlaying"
            ? Visibility.Visible
            : Visibility.Collapsed;
        SearchPage.Visibility = page == "Search"
            ? Visibility.Visible
            : Visibility.Collapsed;
        HistoryPage.Visibility = page == "History"
            ? Visibility.Visible
            : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings"
            ? Visibility.Visible
            : Visibility.Collapsed;

        HeaderTitleText.Text = page switch
        {
            "Search" => "Search",
            "History" => "History",
            "Settings" => "Settings",
            _ => "Now Playing"
        };
        HeaderSubtitleText.Text = page switch
        {
            "Search" => "Find lyrics for any song.",
            "History" => "Revisit recently detected tracks.",
            "Settings" => "Customize your listening experience.",
            _ => "Your music, your lyrics."
        };

        SetNavigationButton(NowPlayingNavButton, page == "NowPlaying");
        SetNavigationButton(SearchNavButton, page == "Search");
        SetNavigationButton(HistoryNavButton, page == "History");
        SetNavigationButton(SettingsNavButton, page == "Settings");

        FooterStatusText.Text = page == "NowPlaying"
            ? "■  READY"
            : $"■  {page.ToUpperInvariant()}";
    }

    private static void SetNavigationButton(Button button, bool isActive)
    {
        button.SetResourceReference(
            Control.BackgroundProperty,
            isActive ? "AccentSurfaceBrush" : "TransparentBrush"
        );
        button.SetResourceReference(
            Control.ForegroundProperty,
            isActive ? "AccentForegroundBrush" : "MutedForegroundBrush"
        );
        button.SetResourceReference(
            Control.BorderBrushProperty,
            isActive ? "PanelBorderBrush" : "TransparentBrush"
        );
    }

    private async void SearchLyricsButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await SearchLyricsInSearchPageAsync(
            SearchTitleTextBox.Text,
            SearchArtistTextBox.Text
        );
    }

    private async Task SearchLyricsInSearchPageAsync(
        string title,
        string artist)
    {
        title = title.Trim();
        artist = artist.Trim();

        if (string.IsNullOrWhiteSpace(title) ||
            string.IsNullOrWhiteSpace(artist))
        {
            SearchLyricsStatusText.Text =
                "Enter both a song title and artist.";
            SearchLyricsResultText.Text = "";
            return;
        }

        SearchLyricsButton.IsEnabled = false;
        SearchLyricsStatusText.Text = "Searching lyric providers...";
        SearchLyricsResultText.Text = "";

        try
        {
            LyricsInfo? lyrics = await _lyricsService.GetLyricsAsync(
                new TrackInfo
                {
                    Title = title,
                    Artist = artist
                }
            );

            if (lyrics == null)
            {
                SearchLyricsStatusText.Text = "Lyrics not found.";
                return;
            }

            SearchLyricsStatusText.Text =
                $"Found via {lyrics.ProviderName}.";

            if (lyrics.IsInstrumental)
            {
                SearchLyricsResultText.Text =
                    "This track is marked as instrumental.";
            }
            else if (lyrics.TimedLines.Count > 0)
            {
                SearchLyricsResultText.Text = string.Join(
                    Environment.NewLine,
                    lyrics.TimedLines.Select(line => line.Text)
                );
            }
            else if (!string.IsNullOrWhiteSpace(lyrics.SyncedLyrics))
            {
                SearchLyricsResultText.Text = string.Join(
                    Environment.NewLine,
                    _lrcParser.Parse(lyrics.SyncedLyrics)
                        .Select(line => line.Text)
                );
            }
            else
            {
                SearchLyricsResultText.Text =
                    lyrics.PlainLyrics ?? "No readable lyrics returned.";
            }
        }
        catch (Exception ex)
        {
            SearchLyricsStatusText.Text = "Search failed.";
            SearchLyricsResultText.Text = ex.Message;
        }
        finally
        {
            SearchLyricsButton.IsEnabled = true;
        }
    }

    private void AddTrackToHistory(TrackInfo track)
    {
        TrackInfo? existing = _historyTracks.FirstOrDefault(item =>
            string.Equals(item.Title, track.Title, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.Artist, track.Artist, StringComparison.OrdinalIgnoreCase)
        );

        if (existing != null)
            _historyTracks.Remove(existing);

        _historyTracks.Insert(
            0,
            new TrackInfo
            {
                Title = track.Title,
                Artist = track.Artist,
                Album = track.Album
            }
        );

        while (_historyTracks.Count > 50)
            _historyTracks.RemoveAt(_historyTracks.Count - 1);

        UpdateHistoryStatus();
    }

    private void UpdateHistoryStatus()
    {
        HistoryStatusText.Text = _historyTracks.Count == 0
            ? "No tracks detected yet."
            : $"{_historyTracks.Count} recent tracks • select one to search its lyrics.";
    }

    private async void HistoryTrackList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (HistoryTrackList.SelectedItem is not TrackInfo track)
            return;

        SearchTitleTextBox.Text = track.Title;
        SearchArtistTextBox.Text = track.Artist;
        ShowPage("Search");
        await SearchLyricsInSearchPageAsync(track.Title, track.Artist);
        HistoryTrackList.SelectedItem = null;
    }

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        _historyTracks.Clear();
        UpdateHistoryStatus();
    }

    private void SettingsChanged(object sender, RoutedEventArgs e)
    {
        _animationsEnabled = AnimationsCheckBox.IsChecked == true;
        _centerActiveLyrics = CenterLyricsCheckBox.IsChecked == true;

        if (!_centerActiveLyrics)
        {
            _isScrollAnimating = false;
        }
        else
        {
            CenterActiveLyric();
        }
    }

    private void ResetSettingsButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        AnimationsCheckBox.IsChecked = true;
        CenterLyricsCheckBox.IsChecked = true;
    }

    private SolidColorBrush GetThemeBrush(string key)
    {
        return (SolidColorBrush)FindResource(key);
    }

    private Color GetThemeColor(string key)
    {
        return GetThemeBrush(key).Color;
    }

    private async Task CheckSpotifyAsync()
    {
        if (_isChecking)
            return;

        _isChecking = true;

        try
        {
            TrackInfo track =
                await _spotifyService.GetCurrentTrackAsync();

            if (track.IsConnected)
            {
                _positionAtLastSync = track.Position;
                _positionClock.Restart();
                _isTrackPlaying = track.IsPlaying;
                _playbackStatus = track.PlaybackStatus;
                _currentDuration = track.Duration;
                UpdatePositionFromClock();
            }
            else
            {
                _isTrackPlaying = false;
                _positionClock.Reset();
                _currentPosition = TimeSpan.Zero;
                _currentDuration = TimeSpan.Zero;
            }

            UpdateTrackUI(track);

            if (track.IsConnected)
            {
                if (!HasTrackMetadata(track))
                {
                    WaitForTrackMetadata();
                }
                else
                {
                    string trackKey =
                        $"{track.Title}|{track.Artist}";

                    if (trackKey != _currentTrackKey)
                    {
                        _currentTrackKey = trackKey;
                        AddTrackToHistory(track);
                        ScrollLyricsToTop();
                        await SearchLyricsAsync(track);
                    }
                    else
                    {
                        UpdateActiveLyric();
                    }
                }
            }
            else
            {
                _currentTrackKey = "";
                _currentPosition = TimeSpan.Zero;

                _lyricLines.Clear();
                _lyricTextBlocks.Clear();
                _lyricCharacterRuns.Clear();
                _activeLyricIndex = -1;
                _activeWordLineIndex = -1;
                _activeWordIndex = -1;

                LyricsPanel.Children.Clear();

                LyricsStatusText.Text = "Waiting for a song";
                LyricsProviderText.Text =
                    "Providers: Better Lyrics · LyricsPlus · lrc.red · LRCLIB · lyrics.ovh";

                ShowMessage(
                    "Play a song on Spotify to find its lyrics."
                );
            }
        }
        catch (Exception ex)
        {
            SpotifyStatusText.Text = "Detection error";
            PlaybackStatusText.Text = ex.Message;
        }
        finally
        {
            _isChecking = false;
        }
    }

    private static bool HasTrackMetadata(TrackInfo track)
    {
        return !string.IsNullOrWhiteSpace(track.Title) &&
            !string.IsNullOrWhiteSpace(track.Artist);
    }

    private void WaitForTrackMetadata()
    {
        if (string.IsNullOrEmpty(_currentTrackKey) &&
            LyricsStatusText.Text == "Waiting for track details")
        {
            return;
        }

        _currentTrackKey = "";
        _lyricLines.Clear();
        _lyricTextBlocks.Clear();
        _lyricCharacterRuns.Clear();
        _activeLyricIndex = -1;
        _activeWordLineIndex = -1;
        _activeWordIndex = -1;
        LyricsStatusText.Text = "Waiting for track details";
        LyricsProviderText.Text =
            "Waiting for Spotify track information.";
        ShowMessage(
            "Spotify is playing, but track details are not available yet."
        );
    }

    private void UpdateTrackUI(TrackInfo track)
    {
        if (!track.IsConnected)
        {
            UpdateAlbumArtwork(null);

            SongTitleText.Text = "No song playing";
            ArtistText.Text = "Waiting for Spotify...";
            AlbumText.Text = "";

            SpotifyStatusText.Text = "Waiting for Spotify";
            PlaybackStatusText.Text =
                "No Spotify media session detected";

            SpotifyStatusIndicator.Fill =
                new SolidColorBrush(
                    Color.FromRgb(255, 199, 0)
                );

            return;
        }

        SongTitleText.Text = string.IsNullOrWhiteSpace(track.Title)
            ? "Waiting for Spotify track details..."
            : track.Title;
        ArtistText.Text = track.Artist;
        AlbumText.Text = track.Album;
        UpdateAlbumArtwork(track);

        SpotifyStatusText.Text = "Spotify Connected";

        string currentTime =
            _currentPosition.ToString(@"mm\:ss");

        string totalTime =
            track.Duration.ToString(@"mm\:ss");

        PlaybackStatusText.Text =
            $"{_playbackStatus}  •  {currentTime} / {totalTime}";

        SpotifyStatusIndicator.Fill =
            new SolidColorBrush(
                Color.FromRgb(34, 197, 94)
            );
    }

    private async Task SearchLyricsAsync(TrackInfo track)
    {
        if (_isSearchingLyrics)
            return;

        _isSearchingLyrics = true;

        _lyricLines.Clear();
        _lyricTextBlocks.Clear();
        _lyricCharacterRuns.Clear();
        LyricsPanel.Children.Clear();

        _activeLyricIndex = -1;
        _activeWordLineIndex = -1;
        _activeWordIndex = -1;

        LyricsStatusText.Text = "Searching lyrics...";
        LyricsProviderText.Text = "Searching lyric providers...";

        ShowMessage(
            "Please wait while LyricFlow searches for lyrics."
        );

        try
        {
            LyricsInfo? lyrics =
                await _lyricsService.GetLyricsAsync(track);

            if (lyrics == null)
            {
                LyricsStatusText.Text = "Lyrics not found";
                LyricsProviderText.Text = "No provider returned lyrics";

                ShowMessage(
                    "Sorry, lyrics for this song could not be found."
                );

                return;
            }

            LyricsProviderText.Text =
                $"Lyrics provider: {lyrics.ProviderName}";

            if (lyrics.IsInstrumental)
            {
                LyricsStatusText.Text = "Instrumental";

                ShowMessage(
                    "This track is marked as instrumental."
                );

                return;
            }

            if (lyrics.IsSynced)
            {
                _lyricLines = lyrics.TimedLines.Count > 0
                    ? lyrics.TimedLines
                    : _lrcParser.Parse(lyrics.SyncedLyrics);
                _lyricLines = _lyricLines
                    .OrderBy(line => line.Timestamp)
                    .ToList();
                foreach (LyricLine line in _lyricLines)
                {
                    line.Words = line.Words
                        .OrderBy(word => word.Timestamp)
                        .ToList();
                }

                bool hasProviderWordTiming =
                    _lyricLines.All(LyricsInfo.HasCompleteWordTiming);
                AddEstimatedWordTiming(_lyricLines);

                if (_lyricLines.Count > 0)
                {
                    LyricsStatusText.Text =
                        $"{(hasProviderWordTiming ? "Word-synced" : "Synced • estimated word timing")} lyrics • {_lyricLines.Count} lines";

                    DisplayParsedLyrics();
                    UpdatePositionFromClock();
                    UpdateActiveLyric(centerActiveLine: _centerActiveLyrics);
                    if (_activeLyricIndex < 0)
                        ScrollLyricsToTop();
                }
                else
                {
                    LyricsStatusText.Text = "Lyrics unavailable";

                    ShowMessage(
                        "The synchronized lyrics could not be read."
                    );
                }
            }
            else if (!string.IsNullOrWhiteSpace(lyrics.PlainLyrics))
            {
                LyricsStatusText.Text = "Plain lyrics • estimated timing";
                _lyricLines = CreateEstimatedLines(lyrics.PlainLyrics);
                DisplayParsedLyrics();
                UpdatePositionFromClock();
                UpdateActiveLyric(centerActiveLine: _centerActiveLyrics);
                if (_activeLyricIndex < 0)
                    ScrollLyricsToTop();
            }
            else
            {
                LyricsStatusText.Text = "Lyrics unavailable";

                ShowMessage(
                    "No readable lyrics were returned."
                );
            }
        }
        catch (Exception ex)
        {
            LyricsStatusText.Text = "Lyrics error";
            ShowMessage(ex.Message);
        }
        finally
        {
            _isSearchingLyrics = false;
        }
    }

    private void DisplayParsedLyrics()
    {
        LyricsPanel.Children.Clear();
        _lyricTextBlocks.Clear();
        _lyricCharacterRuns.Clear();

        foreach (LyricLine line in _lyricLines)
        {
            TextBlock lyricText = new()
            {
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(
                    GetThemeColor("LyricMutedBrush")
                ),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(12, 11, 12, 11),
                Opacity = 0.56,
                RenderTransform = new ScaleTransform(0.92, 0.92),
                RenderTransformOrigin = new Point(0.5, 0.5)
            };

            List<List<Run>> lineCharacterRuns = new();
            if (line.Words.Count > 0)
            {
                foreach (LyricWord word in line.Words)
                {
                    List<Run> characterRuns = new();
                    TextElementEnumerator characters =
                        StringInfo.GetTextElementEnumerator(word.Text);

                    while (characters.MoveNext())
                    {
                        Run characterRun = new(
                            (string)characters.Current!
                        );

                        characterRuns.Add(characterRun);
                        lyricText.Inlines.Add(characterRun);
                    }

                    lineCharacterRuns.Add(characterRuns);
                }
            }
            else
            {
                lyricText.Text = line.Text;
            }

            _lyricTextBlocks.Add(lyricText);
            _lyricCharacterRuns.Add(lineCharacterRuns);
            LyricsPanel.Children.Add(lyricText);
        }

    }

    private void AddEstimatedWordTiming(List<LyricLine> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            LyricLine line = lines[i];
            if (string.IsNullOrWhiteSpace(line.Text))
                continue;

            if (LyricsInfo.HasCompleteWordTiming(line))
                continue;

            TimeSpan end = i + 1 < lines.Count
                ? lines[i + 1].Timestamp
                : _currentDuration > line.Timestamp
                    ? _currentDuration
                    : line.Timestamp + TimeSpan.FromSeconds(4);
            TimeSpan duration = end - line.Timestamp;
            if (duration <= TimeSpan.Zero || duration > TimeSpan.FromSeconds(12))
                duration = TimeSpan.FromSeconds(Math.Clamp(
                    line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length * 0.35,
                    1.5, 6));

            // Some providers return a timestamp for only the first token in a
            // line. That is not enough to drive the word and character sweep,
            // so distribute the line interval across all its text instead.
            line.Words = CreateWords(line.Text, line.Timestamp, duration);
        }
    }

    private List<LyricLine> CreateEstimatedLines(string text)
    {
        string[] sourceLines = text.Split(
            new[] { "\r\n", "\n", "\r" },
            StringSplitOptions.RemoveEmptyEntries);
        List<LyricLine> lines = new();
        string[] trimmedLines = sourceLines
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        if (trimmedLines.Length == 0)
            return lines;

        double[] weights = trimmedLines
            .Select(line => (double)Regex.Matches(line, @"\S+")
                .Cast<Match>()
                .Sum(match => Math.Max(1, match.Value.Length)))
            .ToArray();
        double totalWeight = weights.Sum();
        TimeSpan totalDuration = _currentDuration > TimeSpan.Zero
            ? _currentDuration
            : TimeSpan.FromSeconds(totalWeight * 0.38);
        TimeSpan timestamp = TimeSpan.Zero;
        for (int i = 0; i < trimmedLines.Length; i++)
        {
            string trimmed = trimmedLines[i];
            TimeSpan duration = TimeSpan.FromTicks((long)(
                totalDuration.Ticks * weights[i] / totalWeight));
            lines.Add(new LyricLine
            {
                Timestamp = timestamp,
                Text = trimmed,
                Words = CreateWords(trimmed, timestamp, duration)
            });
            timestamp += duration;
        }
        return lines;
    }

    private static List<LyricWord> CreateWords(
        string text,
        TimeSpan start,
        TimeSpan duration)
    {
        MatchCollection matches = Regex.Matches(text, @"\S+\s*|\s+");
        int weight = matches.Cast<Match>()
            .Sum(match => Math.Max(1, match.Value.Trim().Length));
        List<LyricWord> words = new();
        TimeSpan cursor = start;
        foreach (Match match in matches)
        {
            string part = match.Value;
            int partWeight = Math.Max(1, part.Trim().Length);
            TimeSpan partDuration = TimeSpan.FromTicks(
                duration.Ticks * partWeight / Math.Max(1, weight));
            words.Add(new LyricWord
            {
                Timestamp = cursor,
                Duration = partDuration,
                Text = part
            });
            cursor += partDuration;
        }
        return words;
    }

    private void UpdateActiveLyric(bool centerActiveLine = true)
    {
        if (_lyricLines.Count == 0)
            return;

        int newActiveIndex = -1;

        for (int i = 0; i < _lyricLines.Count; i++)
        {
            if (_lyricLines[i].Timestamp <= _currentPosition)
            {
                newActiveIndex = i;
            }
            else
            {
                break;
            }
        }

        if (newActiveIndex != _activeLyricIndex)
        {
            int previousActiveIndex = _activeLyricIndex;
            _activeLyricIndex = newActiveIndex;

            for (int i = 0; i < _lyricTextBlocks.Count; i++)
            {
                TextBlock lyric = _lyricTextBlocks[i];

                if (i == _activeLyricIndex)
                {
                    lyric.Foreground = GetThemeBrush("AppForegroundBrush");
                    AnimateLyricLine(lyric, isActive: true);
                }
                else
                {
                    lyric.Foreground = GetThemeBrush("LyricMutedBrush");
                    if (i == previousActiveIndex)
                    {
                        AnimateLyricLine(lyric, isActive: false);
                    }
                    else
                    {
                        ResetLyricLineState(lyric, isActive: false);
                    }
                }
            }

            if (centerActiveLine &&
                _centerActiveLyrics &&
                _activeLyricIndex >= 0 &&
                _activeLyricIndex < _lyricTextBlocks.Count)
            {
                CenterActiveLyric();
            }
        }

        UpdateActiveWordHighlight();
    }

    private void UpdatePlaybackPosition()
    {
        UpdatePositionFromClock();

        if (_currentDuration > TimeSpan.Zero || _isTrackPlaying)
        {
            PlaybackStatusText.Text =
                $"{_playbackStatus}  •  {_currentPosition:mm\\:ss} / {_currentDuration:mm\\:ss}";
        }

        UpdateActiveLyric();
    }

    private void UpdatePositionFromClock()
    {
        _currentPosition = _isTrackPlaying
            ? _positionAtLastSync + _positionClock.Elapsed
            : _positionAtLastSync;

        if (_currentDuration > TimeSpan.Zero &&
            _currentPosition > _currentDuration)
        {
            _currentPosition = _currentDuration;
        }
    }

    private void UpdateActiveWordHighlight()
    {
        int lineIndex = _activeLyricIndex;
        int wordIndex = -1;

        if (lineIndex >= 0 &&
            lineIndex < _lyricLines.Count &&
            _lyricLines[lineIndex].Words.Count > 0)
        {
            List<LyricWord> words = _lyricLines[lineIndex].Words;
            for (int i = 0; i < words.Count; i++)
            {
                if (words[i].Timestamp <= _currentPosition)
                    wordIndex = i;
                else
                    break;
            }
        }

        int prevLineIndex = _activeWordLineIndex;

        bool wordChanged =
            lineIndex != _activeWordLineIndex ||
            wordIndex != _activeWordIndex;

        if (wordChanged)
        {
            _activeWordLineIndex = lineIndex;
            _activeWordIndex = wordIndex;

            if (prevLineIndex >= 0 &&
                prevLineIndex != lineIndex &&
                prevLineIndex < _lyricCharacterRuns.Count)
            {
                foreach (List<Run> wordRuns in _lyricCharacterRuns[prevLineIndex])
                {
                    foreach (Run character in wordRuns)
                    {
                        character.ClearValue(TextElement.ForegroundProperty);
                    }
                }
            }

            if (lineIndex >= 0 && lineIndex < _lyricCharacterRuns.Count)
            {
                List<List<Run>> words = _lyricCharacterRuns[lineIndex];
                for (int j = 0; j < words.Count; j++)
                {
                    Color targetColor = GetThemeColor(
                        j < wordIndex
                            ? "LyricPastBrush"
                            : "LyricMutedBrush"
                    );
                    foreach (Run character in words[j])
                    {
                        SetCharacterColor(character, targetColor);
                    }
                }
            }
        }

        UpdateWordSweep(lineIndex, wordIndex);
    }

    private void UpdateWordSweep(int lineIndex, int wordIndex)
    {
        if (lineIndex < 0 ||
            wordIndex < 0 ||
            lineIndex >= _lyricLines.Count ||
            lineIndex >= _lyricCharacterRuns.Count ||
            wordIndex >= _lyricLines[lineIndex].Words.Count ||
            wordIndex >= _lyricCharacterRuns[lineIndex].Count)
        {
            return;
        }

        LyricWord word = _lyricLines[lineIndex].Words[wordIndex];
        double progress = GetWordProgress(lineIndex, wordIndex, word);
        List<Run> characters =
            _lyricCharacterRuns[lineIndex][wordIndex];
        List<int> glyphIndices = Enumerable.Range(0, characters.Count)
            .Where(index =>
                !string.IsNullOrWhiteSpace(characters[index].Text))
            .ToList();
        if (glyphIndices.Count == 0)
            return;

        Color bright = GetThemeColor("LyricPastBrush");
        Color dark = GetThemeColor("LyricMutedBrush");
        const double feather = 1.6;
        double sweepPos = progress * (glyphIndices.Count - 1 + feather);

        for (int i = 0; i < glyphIndices.Count; i++)
        {
            double t = Math.Clamp((sweepPos - i) / feather, 0, 1);
            double eased = t * t * (3 - 2 * t);
            Color color = eased >= 1 || progress >= 1
                ? bright
                : eased <= 0
                    ? dark
                    : InterpolateColor(dark, bright, eased);

            SetCharacterColor(characters[glyphIndices[i]], color);
        }
    }

    private static Color InterpolateColor(
        Color from,
        Color to,
        double progress)
    {
        byte red = (byte)Math.Round(from.R + (to.R - from.R) * progress);
        byte green = (byte)Math.Round(from.G + (to.G - from.G) * progress);
        byte blue = (byte)Math.Round(from.B + (to.B - from.B) * progress);
        return Color.FromRgb(red, green, blue);
    }

    private static void SetCharacterColor(Run character, Color color)
    {
        // Only mutate a brush owned locally by this Run; inherited theme brushes
        // (such as AppForegroundBrush) are unfrozen and shared across lines.
        if (character.ReadLocalValue(TextElement.ForegroundProperty) is SolidColorBrush brush &&
            !brush.IsFrozen)
        {
            if (brush.Color != color)
                brush.Color = color;
        }
        else
        {
            character.Foreground = new SolidColorBrush(color);
        }
    }

    private double GetWordProgress(
        int lineIndex,
        int wordIndex,
        LyricWord word)
    {
        TimeSpan duration = word.Duration;

        if (duration <= TimeSpan.Zero)
        {
            List<LyricWord> words = _lyricLines[lineIndex].Words;
            if (wordIndex + 1 < words.Count)
            {
                duration = words[wordIndex + 1].Timestamp - word.Timestamp;
            }
            else if (lineIndex + 1 < _lyricLines.Count)
            {
                duration =
                    _lyricLines[lineIndex + 1].Timestamp - word.Timestamp;
            }
            else
            {
                duration = TimeSpan.FromMilliseconds(
                    Math.Clamp(word.Text.Trim().Length * 65, 300, 900)
                );
            }
        }

        if (duration <= TimeSpan.Zero)
            return 0;

        return Math.Clamp(
            (_currentPosition - word.Timestamp).TotalMilliseconds /
            duration.TotalMilliseconds,
            0,
            1
        );
    }

    private void UpdateAlbumArtwork(TrackInfo? track)
    {
        if (track == null)
        {
            _artworkTrackKey = "";
            AlbumArtImage.BeginAnimation(UIElement.OpacityProperty, null);
            _albumArtScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _albumArtScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            AlbumArtImage.Source = null;
            AlbumArtImage.Opacity = 0;
            AlbumArtPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        string trackKey = $"{track.Title}|{track.Artist}|{track.Album}";
        if (trackKey == _artworkTrackKey &&
            (track.ArtworkData == null || AlbumArtImage.Source != null))
        {
            return;
        }

        _artworkTrackKey = trackKey;

        if (track.ArtworkData == null)
        {
            AlbumArtImage.BeginAnimation(UIElement.OpacityProperty, null);
            _albumArtScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _albumArtScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            AlbumArtImage.Source = null;
            AlbumArtImage.Opacity = 0;
            AlbumArtPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        BitmapImage artwork = new();
        using (MemoryStream stream = new(track.ArtworkData))
        {
            artwork.BeginInit();
            artwork.CacheOption = BitmapCacheOption.OnLoad;
            artwork.StreamSource = stream;
            artwork.EndInit();
            artwork.Freeze();
        }

        AlbumArtImage.Source = artwork;
        AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
        AnimateAlbumArtwork();
    }

    private void AnimateAlbumArtwork()
    {
        if (!_animationsEnabled)
        {
            AlbumArtImage.Opacity = 1;
            _albumArtScale.ScaleX = 1;
            _albumArtScale.ScaleY = 1;
            return;
        }

        TimeSpan duration = TimeSpan.FromMilliseconds(460);
        CubicEase easing = new()
        {
            EasingMode = EasingMode.EaseOut
        };

        AlbumArtImage.BeginAnimation(UIElement.OpacityProperty, null);
        _albumArtScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _albumArtScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        AlbumArtImage.Opacity = 0;
        _albumArtScale.ScaleX = 0.94;
        _albumArtScale.ScaleY = 0.94;

        AlbumArtImage.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration)
            {
                EasingFunction = easing
            }
        );
        _albumArtScale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, duration) { EasingFunction = easing }
        );
        _albumArtScale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, duration) { EasingFunction = easing }
        );
    }

    private void AnimateLyricLine(TextBlock lyric, bool isActive)
    {
        if (!_animationsEnabled)
        {
            ResetLyricLineState(lyric, isActive);
            return;
        }

        if (lyric.RenderTransform is not ScaleTransform scale)
            return;

        double targetScale = isActive ? 1.07 : 0.92;
        double targetOpacity = isActive ? 1.0 : 0.56;
        TimeSpan duration = TimeSpan.FromMilliseconds(isActive ? 380 : 340);
        CubicEase easing = new()
        {
            EasingMode = EasingMode.EaseOut
        };

        scale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(targetScale, duration) { EasingFunction = easing }
        );
        scale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(targetScale, duration) { EasingFunction = easing }
        );
        lyric.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(targetOpacity, duration) { EasingFunction = easing }
        );
    }

    private static void ResetLyricLineState(TextBlock lyric, bool isActive)
    {
        double targetScale = isActive ? 1.07 : 0.92;
        double targetOpacity = isActive ? 1.0 : 0.56;

        lyric.BeginAnimation(UIElement.OpacityProperty, null);
        lyric.Opacity = targetOpacity;

        if (lyric.RenderTransform is ScaleTransform scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = targetScale;
            scale.ScaleY = targetScale;
        }
    }

    private void LyricsScrollViewer_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        CenterActiveLyric();
    }

    private void CenterActiveLyric()
    {
        if (!_centerActiveLyrics ||
            _activeLyricIndex < 0 ||
            _activeLyricIndex >= _lyricTextBlocks.Count)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (_activeLyricIndex < 0 ||
                    _activeLyricIndex >= _lyricTextBlocks.Count)
                {
                    return;
                }

                TextBlock lyric = _lyricTextBlocks[_activeLyricIndex];
                Point lyricCenter = lyric.TranslatePoint(
                    new Point(0, lyric.ActualHeight / 2),
                    LyricsScrollViewer
                );

                AnimateScrollToOffset(
                    LyricsScrollViewer.VerticalOffset +
                    lyricCenter.Y -
                    LyricsScrollViewer.ViewportHeight / 2
                );
            })
        );
    }

    private void ScrollLyricsToTop()
    {
        _isScrollAnimating = false;
        _scrollCurrentOffset = 0;
        _scrollTargetOffset = 0;
        LyricsScrollViewer.ScrollToVerticalOffset(0);
    }

    private void AnimateScrollToOffset(double offset)
    {
        double clampedTarget = Math.Clamp(
            offset,
            0,
            LyricsScrollViewer.ScrollableHeight
        );

        if (!_animationsEnabled)
        {
            _isScrollAnimating = false;
            _scrollCurrentOffset = clampedTarget;
            _scrollTargetOffset = clampedTarget;
            LyricsScrollViewer.ScrollToVerticalOffset(clampedTarget);
            return;
        }

        _scrollCurrentOffset = LyricsScrollViewer.VerticalOffset;
        _scrollTargetOffset = clampedTarget;

        if (Math.Abs(_scrollTargetOffset - _scrollCurrentOffset) < 0.5)
            return;

        _isScrollAnimating = true;
    }

    private void StepScrollAnimation(double deltaSeconds)
    {
        double factor = 1 - Math.Exp(-deltaSeconds * 8.5);
        _scrollCurrentOffset += (_scrollTargetOffset - _scrollCurrentOffset) * factor;
        LyricsScrollViewer.ScrollToVerticalOffset(_scrollCurrentOffset);

        if (Math.Abs(_scrollTargetOffset - _scrollCurrentOffset) < 0.35)
        {
            LyricsScrollViewer.ScrollToVerticalOffset(_scrollTargetOffset);
            _scrollCurrentOffset = _scrollTargetOffset;
            _isScrollAnimating = false;
        }
    }

    private void ShowMessage(string message)
    {
        LyricsPanel.Children.Clear();
        _lyricTextBlocks.Clear();
        _lyricCharacterRuns.Clear();
        _activeLyricIndex = -1;
        _activeWordLineIndex = -1;
        _activeWordIndex = -1;

        TextBlock messageText = new()
        {
            Text = message,
            FontSize = 17,
            Foreground = GetThemeBrush("AppForegroundBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Opacity = 0.7
        };

        LyricsPanel.Children.Add(messageText);
        ScrollLyricsToTop();
    }

    private void MainWindow_Closed(
        object? sender,
        EventArgs e)
    {
        CompositionTarget.Rendering -= CompositionTarget_Rendering;
        _detectionTimer.Stop();
        _playbackTimer.Stop();
    }
}
