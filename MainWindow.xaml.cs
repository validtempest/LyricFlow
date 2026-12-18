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
    private List<LyricLine> _backingVocalLines = new();
    private readonly Dictionary<LyricLine, BackingVocalVisual> _activeBackingVocalVisuals = new();
    private readonly List<TextBlock> _lyricTextBlocks = new();
    private readonly List<StackPanel> _lineBackingPanels = new();
    private readonly List<List<List<Run>>> _lyricCharacterRuns = new();
    private readonly ObservableCollection<TrackInfo> _historyTracks = new();
    private readonly ScaleTransform _albumArtScale = new();

    private bool _animationsEnabled = true;
    private bool _centerActiveLyrics = true;
    private bool _alwaysOnTopEnabled = true;
    private bool _isCompactMode;
    private bool _syncingSettings;
    private double _defaultWindowWidth = 1120;
    private double _defaultWindowHeight = 740;
    private double _defaultWindowLeft;
    private double _defaultWindowTop;
    private WindowState _defaultWindowState = WindowState.Normal;
    private double _lyricBaseFontSize = 20;
    private string _selectedProvider = "Auto";
    private TimeSpan _lyricOffset = TimeSpan.Zero;
    private TrackInfo? _currentTrack;
    private TimeSpan EffectivePosition => _currentPosition + _lyricOffset;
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

        SidebarAnimationsCheckBox.IsChecked = true;
        SidebarCenterCheckBox.IsChecked = true;
        SidebarAlwaysOnTopCheckBox.IsChecked = true;
        ApplyTopmostState();
        AlbumArtImage.RenderTransform = _albumArtScale;
        AlbumArtImage.RenderTransformOrigin = new Point(0.5, 0.5);
        HistoryTrackList.ItemsSource = _historyTracks;
        LyricsScrollViewer.SizeChanged += LyricsScrollViewer_SizeChanged;
        TimelineTrackGrid.SizeChanged += (_, _) => UpdateTimelineBar();
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        StateChanged += MainWindow_StateChanged;
        ShowPage("NowPlaying");
    }

    private void CompactModeButton_Click(object sender, RoutedEventArgs e)
    {
        SetCompactMode(true);
    }

    private void CompactBackButton_Click(object sender, RoutedEventArgs e)
    {
        SetCompactMode(false);
    }

    private void CompactHeaderBar_MouseLeftButtonDown(
        object sender,
        System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_isCompactMode && e.ChangedButton == System.Windows.Input.MouseButton.Left)
        {
            DragMove();
        }
    }

    private void SetCompactMode(bool compact)
    {
        if (_isCompactMode == compact)
            return;

        _isCompactMode = compact;

        if (compact)
        {
            _defaultWindowState = WindowState;
            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;

            _defaultWindowWidth = Width;
            _defaultWindowHeight = Height;
            _defaultWindowLeft = Left;
            _defaultWindowTop = Top;

            ShowPage("NowPlaying");

            TitleBarBorder.Visibility = Visibility.Collapsed;
            LeftSidebarBorder.Visibility = Visibility.Collapsed;
            TopHeaderBar.Visibility = Visibility.Collapsed;
            TrackCardBorder.Visibility = Visibility.Collapsed;
            StageHeaderDock.Visibility = Visibility.Collapsed;
            LyricsProviderText.Visibility = Visibility.Collapsed;
            FooterBarBorder.Visibility = Visibility.Collapsed;

            TrackCardColumn.Width = new GridLength(0);
            SidebarColumn.Width = new GridLength(0);
            MainContentGrid.Margin = new Thickness(12);
            CompactHeaderBar.Visibility = Visibility.Visible;

            MinWidth = 360;
            MinHeight = 300;
            Width = 480;
            Height = 520;
        }
        else
        {
            CompactHeaderBar.Visibility = Visibility.Collapsed;

            TitleBarBorder.Visibility = Visibility.Visible;
            LeftSidebarBorder.Visibility = Visibility.Visible;
            TopHeaderBar.Visibility = Visibility.Visible;
            TrackCardBorder.Visibility = Visibility.Visible;
            StageHeaderDock.Visibility = Visibility.Visible;
            LyricsProviderText.Visibility = Visibility.Visible;
            FooterBarBorder.Visibility = Visibility.Visible;

            SidebarColumn.Width = new GridLength(246);
            TrackCardColumn.Width = new GridLength(330);
            MainContentGrid.Margin = new Thickness(20, 14, 20, 16);

            MinWidth = 900;
            MinHeight = 640;
            Width = _defaultWindowWidth;
            Height = _defaultWindowHeight;
            if (!double.IsNaN(_defaultWindowLeft) && !double.IsNaN(_defaultWindowTop))
            {
                Left = _defaultWindowLeft;
                Top = _defaultWindowTop;
            }
            if (_defaultWindowState == WindowState.Maximized)
                WindowState = WindowState.Maximized;
        }

        ApplyTopmostState();
        CenterActiveLyric();
    }

    private void ApplyTopmostState()
    {
        Topmost = _isCompactMode && _alwaysOnTopEnabled;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        MaximizeButton.Content = WindowState == WindowState.Maximized
            ? "❐"
            : "□";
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
            FooterStatusText.Text = ex.Message;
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

        if ((_isTrackPlaying || _activeBackingVocalVisuals.Count > 0) &&
            (_lyricLines.Count > 0 || _backingVocalLines.Count > 0))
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

        HeaderTitleText.Text = page switch
        {
            "Search" => "Search",
            "History" => "History",
            _ => "Now Playing"
        };
        HeaderSubtitleText.Text = page switch
        {
            "Search" => "Find lyrics for any song",
            "History" => "Recently detected tracks",
            _ => "Your music, your lyrics"
        };

        SetNavigationButton(NowPlayingNavButton, page == "NowPlaying");
        SetNavigationButton(SearchNavButton, page == "Search");
        SetNavigationButton(HistoryNavButton, page == "History");

        FooterStatusText.Text = page == "NowPlaying"
            ? "Ready"
            : page;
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
    }

    private async void QuickSearchTextBox_KeyDown(
        object sender,
        System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
            return;

        string query = QuickSearchTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
            return;

        string[] parts = query.Split(
            new[] { " - " },
            2,
            StringSplitOptions.TrimEntries
        );
        SearchTitleTextBox.Text = parts[0];
        SearchArtistTextBox.Text = parts.Length > 1
            ? parts[1]
            : _currentTrack?.Artist ?? "";
        ShowPage("Search");
        if (!string.IsNullOrWhiteSpace(SearchTitleTextBox.Text) &&
            !string.IsNullOrWhiteSpace(SearchArtistTextBox.Text))
        {
            await SearchLyricsInSearchPageAsync(
                SearchTitleTextBox.Text,
                SearchArtistTextBox.Text
            );
        }
        else
        {
            SearchArtistTextBox.Focus();
        }
    }

    private async void ResyncLyricsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTrack != null && HasTrackMetadata(_currentTrack))
        {
            await SearchLyricsAsync(_currentTrack);
        }
    }

    private void ManualSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTrack != null)
        {
            SearchTitleTextBox.Text = _currentTrack.Title;
            SearchArtistTextBox.Text = _currentTrack.Artist;
        }
        ShowPage("Search");
        SearchTitleTextBox.Focus();
    }

    private void AutoScrollPillButton_Click(object sender, RoutedEventArgs e)
    {
        SidebarCenterCheckBox.IsChecked = !_centerActiveLyrics;
    }

    private void CenterActiveButton_Click(object sender, RoutedEventArgs e)
    {
        CenterActiveLyric();
    }

    private void CycleFontSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _lyricBaseFontSize = _lyricBaseFontSize switch
        {
            < 20 => 20,
            < 23 => 23,
            _ => 18
        };

        foreach (TextBlock lyric in _lyricTextBlocks)
            lyric.FontSize = _lyricBaseFontSize;

        foreach (BackingVocalVisual visual in _activeBackingVocalVisuals.Values)
            visual.TextBlock.FontSize = Math.Max(13, _lyricBaseFontSize - 6);

        CenterActiveLyric();
    }

    private async void ProviderComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ProviderComboBox.SelectedItem is not ComboBoxItem item)
            return;

        string chosen = item.Content?.ToString() ?? "Auto";
        if (string.Equals(chosen, _selectedProvider, StringComparison.Ordinal))
            return;

        _selectedProvider = chosen;

        if (_currentTrack != null && HasTrackMetadata(_currentTrack))
        {
            await SearchLyricsAsync(_currentTrack);
        }
    }

    private void OffsetMinusHalfButton_Click(object sender, RoutedEventArgs e)
    {
        AdjustLyricOffset(-0.5);
    }

    private void OffsetMinusTenthButton_Click(object sender, RoutedEventArgs e)
    {
        AdjustLyricOffset(-0.1);
    }

    private void OffsetPlusTenthButton_Click(object sender, RoutedEventArgs e)
    {
        AdjustLyricOffset(0.1);
    }

    private void OffsetPlusHalfButton_Click(object sender, RoutedEventArgs e)
    {
        AdjustLyricOffset(0.5);
    }

    private void OffsetResetButton_Click(object sender, RoutedEventArgs e)
    {
        _lyricOffset = TimeSpan.Zero;
        UpdateOffsetDisplay();
        UpdateActiveLyric();
    }

    private void AdjustLyricOffset(double deltaSeconds)
    {
        double nextSeconds = Math.Clamp(
            _lyricOffset.TotalSeconds + deltaSeconds,
            -30.0,
            30.0
        );
        _lyricOffset = TimeSpan.FromSeconds(Math.Round(nextSeconds, 1));
        UpdateOffsetDisplay();
        UpdateActiveLyric();
    }

    private void UpdateOffsetDisplay()
    {
        double sec = _lyricOffset.TotalSeconds;
        OffsetResetButton.Content = sec switch
        {
            > 0.05 => $"+{sec.ToString("0.0", CultureInfo.InvariantCulture)}s",
            < -0.05 => $"{sec.ToString("0.0", CultureInfo.InvariantCulture)}s",
            _ => "0.0s"
        };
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
        HistoryCountBadgeText.Text = $"{_historyTracks.Count}/50";
        FooterRightText.Text = $"History: {_historyTracks.Count}/50 songs • WPF Fluent Client";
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

    private void SidebarSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingSettings)
            return;

        _syncingSettings = true;
        try
        {
            _animationsEnabled = SidebarAnimationsCheckBox.IsChecked == true;
            _centerActiveLyrics = SidebarCenterCheckBox.IsChecked == true;
            _alwaysOnTopEnabled = SidebarAlwaysOnTopCheckBox.IsChecked == true;
            ApplyTopmostState();
            AutoScrollPillButton.Content = _centerActiveLyrics
                ? "Auto-Scroll: ON"
                : "Auto-Scroll: OFF";
        }
        finally
        {
            _syncingSettings = false;
        }

        if (!_centerActiveLyrics)
        {
            _isScrollAnimating = false;
        }
        else
        {
            CenterActiveLyric();
        }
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
            _currentTrack = track;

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
                        _lyricOffset = TimeSpan.Zero;
                        UpdateOffsetDisplay();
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
                _backingVocalLines.Clear();
                ClearBackingVocals();
                _lyricTextBlocks.Clear();
                _lyricCharacterRuns.Clear();
                _activeLyricIndex = -1;
                _activeWordLineIndex = -1;
                _activeWordIndex = -1;

                LyricsPanel.Children.Clear();

                LyricsStatusText.Text = "Waiting for a song";
                LyricsProviderText.Text =
                    "Providers: LiriQo · Better Lyrics · LyricsPlus · lrc.red · LRCLIB · lyrics.ovh";

                ShowMessage(
                    "Play a song on Spotify to find its lyrics."
                );
            }
        }
        catch (Exception ex)
        {
            FooterStatusText.Text = ex.Message;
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
        _backingVocalLines.Clear();
        ClearBackingVocals();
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
            CompactSongTitleText.Text = "No song playing";
            CompactArtistText.Text = "Waiting for Spotify...";
            CompactTimestampText.Text = "00:00 / 00:00";
            FooterStatusText.Text = "Waiting for Spotify";

            CurrentTimeText.Text = "00:00";
            TotalTimeText.Text = "00:00";
            UpdateTimelineBar();

            return;
        }

        string displayTitle = string.IsNullOrWhiteSpace(track.Title)
            ? "Waiting for Spotify track details..."
            : track.Title;
        SongTitleText.Text = displayTitle;
        ArtistText.Text = track.Artist;
        AlbumText.Text = track.Album;
        CompactSongTitleText.Text = displayTitle;
        CompactArtistText.Text = track.Artist;
        UpdateAlbumArtwork(track);

        CurrentTimeText.Text = _currentPosition.ToString(@"mm\:ss");
        TotalTimeText.Text = track.Duration.ToString(@"mm\:ss");
        CompactTimestampText.Text = $"{_currentPosition:mm\\:ss} / {track.Duration:mm\\:ss}";
        UpdateTimelineBar();

        FooterStatusText.Text = $"{_playbackStatus} • {_currentPosition:mm\\:ss} / {track.Duration:mm\\:ss}";
    }

    private async Task SearchLyricsAsync(TrackInfo track)
    {
        if (_isSearchingLyrics)
            return;

        _isSearchingLyrics = true;

        _lyricLines.Clear();
        _backingVocalLines.Clear();
        ClearBackingVocals();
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
                await _lyricsService.GetLyricsAsync(track, _selectedProvider);

            if (lyrics == null)
            {
                LyricsStatusText.Text = "LYRICS • Not found";
                LyricsProviderText.Text = "No provider returned lyrics";

                ShowMessage(
                    "Sorry, lyrics for this song could not be found."
                );

                return;
            }

            LyricsProviderText.Text =
                $"Provider: {lyrics.ProviderName}";

            if (lyrics.IsInstrumental)
            {
                LyricsStatusText.Text = "LYRICS • Instrumental";

                ShowMessage(
                    "This track is marked as instrumental."
                );

                return;
            }

            if (lyrics.IsSynced)
            {
                List<LyricLine> allLines = lyrics.TimedLines.Count > 0
                    ? lyrics.TimedLines
                    : _lrcParser.Parse(lyrics.SyncedLyrics);

                _lyricLines = allLines
                    .Where(line => !line.IsBackingVocal)
                    .OrderBy(line => line.Timestamp)
                    .ToList();
                _backingVocalLines = allLines
                    .Where(line => line.IsBackingVocal)
                    .OrderBy(line => line.Timestamp)
                    .ToList();

                foreach (LyricLine line in _lyricLines)
                {
                    line.Words = line.Words
                        .OrderBy(word => word.Timestamp)
                        .ToList();
                }

                NormalizeBackingVocalEndTimestamps(_backingVocalLines, _lyricLines);

                bool hasProviderWordTiming =
                    _lyricLines.All(LyricsInfo.HasCompleteWordTiming);
                AddEstimatedWordTiming(_lyricLines);

                if (_lyricLines.Count > 0)
                {
                    LyricsStatusText.Text =
                        $"LYRICS ({lyrics.ProviderName}) • {(hasProviderWordTiming ? "Word-Synced" : "Synced")} · {_lyricLines.Count} lines";

                    DisplayParsedLyrics();
                    UpdatePositionFromClock();
                    UpdateActiveLyric(centerActiveLine: _centerActiveLyrics);
                    if (_activeLyricIndex < 0)
                        ScrollLyricsToTop();
                }
                else
                {
                    LyricsStatusText.Text = "LYRICS • Unavailable";

                    ShowMessage(
                        "The synchronized lyrics could not be read."
                    );
                }
            }
            else if (!string.IsNullOrWhiteSpace(lyrics.PlainLyrics))
            {
                LyricsStatusText.Text = $"LYRICS ({lyrics.ProviderName}) • Plain";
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
        _lineBackingPanels.Clear();
        _lyricCharacterRuns.Clear();

        foreach (LyricLine line in _lyricLines)
        {
            TextBlock lyricText = new()
            {
                FontSize = _lyricBaseFontSize,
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

            List<List<Run>> lineCharacterRuns = line.Words.Count > 0
                ? BuildCharacterRuns(lyricText, line.Words)
                : new();

            if (line.Words.Count == 0)
            {
                lyricText.Text = line.Text;
            }

            StackPanel lineBackingPanel = new()
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(12, -2, 12, 4)
            };

            _lyricTextBlocks.Add(lyricText);
            _lineBackingPanels.Add(lineBackingPanel);
            _lyricCharacterRuns.Add(lineCharacterRuns);
            LyricsPanel.Children.Add(lyricText);
            LyricsPanel.Children.Add(lineBackingPanel);
        }
    }

    private static List<List<Run>> BuildCharacterRuns(
        TextBlock target,
        List<LyricWord> words)
    {
        List<List<Run>> lineCharacterRuns = new();
        foreach (LyricWord word in words)
        {
            List<Run> characterRuns = new();
            TextElementEnumerator characters =
                StringInfo.GetTextElementEnumerator(word.Text);

            while (characters.MoveNext())
            {
                Run characterRun = new((string)characters.Current!);
                characterRuns.Add(characterRun);
                target.Inlines.Add(characterRun);
            }

            lineCharacterRuns.Add(characterRuns);
        }

        return lineCharacterRuns;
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
        if (_lyricLines.Count == 0 && _backingVocalLines.Count == 0)
            return;

        if (_lyricLines.Count > 0)
        {
            TimeSpan syncPos = EffectivePosition;
            int newActiveIndex = -1;

            for (int i = 0; i < _lyricLines.Count; i++)
            {
                if (_lyricLines[i].Timestamp <= syncPos)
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

        UpdateBackingVocals();
    }

    private static void NormalizeBackingVocalEndTimestamps(
        List<LyricLine> backingVocals,
        List<LyricLine> mainLines)
    {
        foreach (LyricLine bg in backingVocals)
        {
            if (bg.EndTimestamp > bg.Timestamp)
                continue;

            TimeSpan? nextMain = mainLines
                .FirstOrDefault(main => main.Timestamp > bg.Timestamp)
                ?.Timestamp;

            TimeSpan duration = nextMain.HasValue
                ? TimeSpan.FromSeconds(Math.Clamp((nextMain.Value - bg.Timestamp).TotalSeconds, 1.5, 5.0))
                : TimeSpan.FromSeconds(3.0);

            bg.EndTimestamp = bg.Timestamp + duration;
        }
    }

    private Panel GetBackingVocalHostPanel(LyricLine backingLine)
    {
        if (_lineBackingPanels.Count == 0 || _lyricLines.Count == 0)
            return LyricsPanel;

        int targetIndex = 0;
        for (int i = 0; i < _lyricLines.Count; i++)
        {
            if (_lyricLines[i].Timestamp <= backingLine.Timestamp)
                targetIndex = i;
            else
                break;
        }

        return _lineBackingPanels[Math.Min(targetIndex, _lineBackingPanels.Count - 1)];
    }

    private void UpdateBackingVocals()
    {
        if (_backingVocalLines.Count == 0 && _activeBackingVocalVisuals.Count == 0)
            return;

        TimeSpan syncPos = EffectivePosition;
        HashSet<LyricLine> shouldBeActive = new();
        foreach (LyricLine bg in _backingVocalLines)
        {
            if (bg.Timestamp <= syncPos && syncPos < bg.EndTimestamp)
            {
                shouldBeActive.Add(bg);
            }
        }

        foreach (LyricLine activeLine in shouldBeActive)
        {
            if (!_activeBackingVocalVisuals.TryGetValue(activeLine, out BackingVocalVisual? visual))
            {
                Panel hostPanel = GetBackingVocalHostPanel(activeLine);
                TranslateTransform translate = new(0, 8);
                ScaleTransform layoutScale = new(1, 0);
                TextBlock textBlock = new()
                {
                    FontSize = Math.Max(13, _lyricBaseFontSize - 6),
                    FontStyle = FontStyles.Italic,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(Color.FromRgb(145, 168, 198)),
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 4),
                    Opacity = 0,
                    RenderTransform = translate
                };

                List<List<Run>> wordRuns = activeLine.Words.Count > 0
                    ? BuildCharacterRuns(textBlock, activeLine.Words)
                    : new();

                if (activeLine.Words.Count == 0)
                {
                    textBlock.Text = activeLine.Text;
                }

                Border container = new()
                {
                    Child = textBlock,
                    ClipToBounds = true,
                    LayoutTransform = layoutScale
                };

                visual = new BackingVocalVisual(container, textBlock, translate, layoutScale, hostPanel, wordRuns);
                _activeBackingVocalVisuals[activeLine] = visual;
                hostPanel.Children.Add(container);
                AnimateBackingVocalIn(visual);
            }
            else if (visual.IsRemoving)
            {
                visual.IsRemoving = false;
                AnimateBackingVocalIn(visual);
            }

            if (visual.WordRuns.Count > 0)
            {
                UpdateBackingVocalWordSweep(activeLine, visual);
            }
        }

        List<LyricLine> toRemove = _activeBackingVocalVisuals.Keys
            .Where(line => !shouldBeActive.Contains(line))
            .ToList();

        foreach (LyricLine line in toRemove)
        {
            BackingVocalVisual visual = _activeBackingVocalVisuals[line];
            if (!visual.IsRemoving)
            {
                visual.IsRemoving = true;
                AnimateBackingVocalOut(line, visual);
            }
        }
    }

    private void UpdateBackingVocalWordSweep(LyricLine line, BackingVocalVisual visual)
    {
        List<LyricWord> words = line.Words;
        if (words.Count == 0 || visual.WordRuns.Count == 0)
            return;

        Color baseColor = Color.FromRgb(126, 146, 174);
        Color activeColor = Color.FromRgb(124, 232, 255);
        Color pastColor = Color.FromRgb(165, 224, 255);

        TimeSpan syncPos = EffectivePosition;
        int wordCount = Math.Min(words.Count, visual.WordRuns.Count);
        for (int w = 0; w < wordCount; w++)
        {
            LyricWord word = words[w];
            List<Run> chars = visual.WordRuns[w];

            TimeSpan duration = word.Duration;
            if (duration <= TimeSpan.Zero)
            {
                duration = w + 1 < wordCount
                    ? words[w + 1].Timestamp - word.Timestamp
                    : line.EndTimestamp > word.Timestamp
                        ? line.EndTimestamp - word.Timestamp
                        : TimeSpan.FromMilliseconds(450);
            }

            if (syncPos < word.Timestamp)
            {
                foreach (Run c in chars)
                    SetCharacterColor(c, baseColor);
                continue;
            }

            double progress = duration > TimeSpan.Zero
                ? Math.Clamp((syncPos - word.Timestamp).TotalMilliseconds / duration.TotalMilliseconds, 0, 1)
                : 1;

            if (progress >= 1 && w < wordCount - 1 && syncPos >= words[w + 1].Timestamp)
            {
                foreach (Run c in chars)
                    SetCharacterColor(c, pastColor);
                continue;
            }

            List<int> glyphIndices = Enumerable.Range(0, chars.Count)
                .Where(idx => !string.IsNullOrWhiteSpace(chars[idx].Text))
                .ToList();
            if (glyphIndices.Count == 0)
                continue;

            const double feather = 1.6;
            double sweepPos = progress * (glyphIndices.Count - 1 + feather);

            for (int i = 0; i < glyphIndices.Count; i++)
            {
                double t = Math.Clamp((sweepPos - i) / feather, 0, 1);
                double eased = t * t * (3 - 2 * t);
                Color color = eased >= 1 || progress >= 1
                    ? activeColor
                    : eased <= 0
                        ? baseColor
                        : InterpolateColor(baseColor, activeColor, eased);

                SetCharacterColor(chars[glyphIndices[i]], color);
            }
        }
    }

    private void AnimateBackingVocalIn(BackingVocalVisual visual)
    {
        const double targetOpacity = 0.85;
        if (!_animationsEnabled)
        {
            visual.TextBlock.BeginAnimation(UIElement.OpacityProperty, null);
            visual.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            visual.LayoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            visual.TextBlock.Opacity = targetOpacity;
            visual.Translate.Y = 0;
            visual.LayoutScale.ScaleY = 1;
            return;
        }

        TimeSpan duration = TimeSpan.FromMilliseconds(260);
        CubicEase easing = new() { EasingMode = EasingMode.EaseOut };

        visual.LayoutScale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, duration) { EasingFunction = easing }
        );
        visual.TextBlock.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(targetOpacity, duration) { EasingFunction = easing }
        );
        visual.Translate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(0, duration) { EasingFunction = easing }
        );
    }

    private void AnimateBackingVocalOut(LyricLine line, BackingVocalVisual visual)
    {
        if (!_animationsEnabled)
        {
            visual.HostPanel.Children.Remove(visual.Container);
            _activeBackingVocalVisuals.Remove(line);
            return;
        }

        TimeSpan duration = TimeSpan.FromMilliseconds(240);
        CubicEase easing = new() { EasingMode = EasingMode.EaseInOut };

        DoubleAnimation collapse = new(0, duration) { EasingFunction = easing };
        collapse.Completed += (_, _) =>
        {
            if (visual.IsRemoving)
            {
                visual.HostPanel.Children.Remove(visual.Container);
                _activeBackingVocalVisuals.Remove(line);
            }
        };

        visual.LayoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, collapse);
        visual.TextBlock.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, duration) { EasingFunction = easing }
        );
        visual.Translate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(8, duration) { EasingFunction = easing }
        );
    }

    private void ClearBackingVocals()
    {
        foreach (BackingVocalVisual visual in _activeBackingVocalVisuals.Values)
        {
            visual.IsRemoving = false;
            visual.TextBlock.BeginAnimation(UIElement.OpacityProperty, null);
            visual.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            visual.LayoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            visual.HostPanel.Children.Remove(visual.Container);
        }

        _activeBackingVocalVisuals.Clear();
    }

    private sealed class BackingVocalVisual
    {
        public BackingVocalVisual(
            Border container,
            TextBlock textBlock,
            TranslateTransform translate,
            ScaleTransform layoutScale,
            Panel hostPanel,
            List<List<Run>> wordRuns)
        {
            Container = container;
            TextBlock = textBlock;
            Translate = translate;
            LayoutScale = layoutScale;
            HostPanel = hostPanel;
            WordRuns = wordRuns;
        }

        public Border Container { get; }
        public TextBlock TextBlock { get; }
        public TranslateTransform Translate { get; }
        public ScaleTransform LayoutScale { get; }
        public Panel HostPanel { get; }
        public List<List<Run>> WordRuns { get; }
        public bool IsRemoving { get; set; }
    }

    private void UpdatePlaybackPosition()
    {
        UpdatePositionFromClock();

        CurrentTimeText.Text = _currentPosition.ToString(@"mm\:ss");
        TotalTimeText.Text = _currentDuration.ToString(@"mm\:ss");
        CompactTimestampText.Text = $"{_currentPosition:mm\\:ss} / {_currentDuration:mm\\:ss}";
        UpdateTimelineBar();

        if (_currentDuration > TimeSpan.Zero || _isTrackPlaying)
        {
            FooterStatusText.Text = $"{_playbackStatus} • {_currentPosition:mm\\:ss} / {_currentDuration:mm\\:ss}";
        }

        UpdateActiveLyric();
    }

    private void UpdateTimelineBar()
    {
        double trackWidth = TimelineTrackGrid.ActualWidth;
        if (trackWidth <= 0 || _currentDuration <= TimeSpan.Zero)
        {
            TimelineFillBar.Width = 0;
            TimelineThumb.Visibility = Visibility.Collapsed;
            return;
        }

        double ratio = Math.Clamp(
            _currentPosition.TotalMilliseconds / _currentDuration.TotalMilliseconds,
            0,
            1
        );
        double fillWidth = trackWidth * ratio;
        TimelineFillBar.Width = fillWidth;
        TimelineThumb.Margin = new Thickness(Math.Max(0, fillWidth - 5), 0, 0, 0);
        TimelineThumb.Visibility = Visibility.Visible;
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
            TimeSpan syncPos = EffectivePosition;
            List<LyricWord> words = _lyricLines[lineIndex].Words;
            for (int i = 0; i < words.Count; i++)
            {
                if (words[i].Timestamp <= syncPos)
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
            (EffectivePosition - word.Timestamp).TotalMilliseconds /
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
            AmbientArtworkImage.Source = null;
            AlbumArtPlaceholder.Visibility = Visibility.Visible;
            UpdateAmbientColorsFromArtwork(null);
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
            AmbientArtworkImage.Source = null;
            AlbumArtPlaceholder.Visibility = Visibility.Visible;
            UpdateAmbientColorsFromArtwork(null);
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
        AmbientArtworkImage.Source = artwork;
        AlbumArtPlaceholder.Visibility = Visibility.Collapsed;
        AnimateAlbumArtwork();
        UpdateAmbientColorsFromArtwork(artwork);
    }

    private void UpdateAmbientColorsFromArtwork(BitmapImage? artwork)
    {
        Color warm = Color.FromRgb(194, 106, 27);
        Color teal = Color.FromRgb(13, 122, 114);
        Color indigo = Color.FromRgb(40, 53, 147);

        if (artwork != null)
        {
            try
            {
                const int sampleSize = 16;
                var scaled = new TransformedBitmap(
                    artwork,
                    new ScaleTransform(
                        sampleSize / Math.Max(1.0, artwork.PixelWidth),
                        sampleSize / Math.Max(1.0, artwork.PixelHeight)
                    )
                );
                var converted = new FormatConvertedBitmap(
                    scaled,
                    PixelFormats.Bgra32,
                    null,
                    0
                );
                byte[] pixels = new byte[sampleSize * sampleSize * 4];
                converted.CopyPixels(pixels, sampleSize * 4, 0);

                Color bestWarm = warm;
                Color bestTeal = teal;
                Color bestIndigo = indigo;
                double maxWarmScore = -1;
                double maxTealScore = -1;
                double maxIndigoScore = -1;

                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte b = pixels[i];
                    byte g = pixels[i + 1];
                    byte r = pixels[i + 2];

                    int max = Math.Max(r, Math.Max(g, b));
                    int min = Math.Min(r, Math.Min(g, b));
                    double saturation = max == 0 ? 0 : (max - min) / (double)max;
                    double brightness = max / 255.0;
                    if (brightness < 0.12)
                        continue;

                    double warmScore = (r * 1.2 + g * 0.4 - b * 0.7) * (0.4 + saturation);
                    if (warmScore > maxWarmScore)
                    {
                        maxWarmScore = warmScore;
                        bestWarm = Color.FromRgb(r, g, b);
                    }

                    double tealScore = (g * 1.1 + b * 0.9 - r * 0.6) * (0.4 + saturation);
                    if (tealScore > maxTealScore)
                    {
                        maxTealScore = tealScore;
                        bestTeal = Color.FromRgb(r, g, b);
                    }

                    double indigoScore = (b * 1.2 - g * 0.3 + r * 0.2) * (0.3 + saturation);
                    if (indigoScore > maxIndigoScore)
                    {
                        maxIndigoScore = indigoScore;
                        bestIndigo = Color.FromRgb(r, g, b);
                    }
                }

                warm = bestWarm;
                teal = bestTeal;
                indigo = bestIndigo;
            }
            catch
            {
                // Keep default ambient palette if pixel sampling fails
            }
        }

        AnimateAmbientStop(AmbientWarmStop, warm);
        AnimateAmbientStop(AmbientTealStop, teal);
        AnimateAmbientStop(AmbientIndigoStop, indigo);
    }

    private void AnimateAmbientStop(GradientStop stop, Color targetColor)
    {
        if (!_animationsEnabled)
        {
            stop.BeginAnimation(GradientStop.ColorProperty, null);
            stop.Color = targetColor;
            return;
        }

        stop.BeginAnimation(
            GradientStop.ColorProperty,
            new ColorAnimation(targetColor, TimeSpan.FromMilliseconds(750))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            }
        );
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
        ClearBackingVocals();
        _lyricTextBlocks.Clear();
        _lineBackingPanels.Clear();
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
