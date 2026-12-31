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
using System.Windows.Media.Effects;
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
    private readonly List<TextBlock?> _lyricRomanTextBlocks = new();
    private readonly List<TextBlock?> _lyricTranslationTextBlocks = new();
    private readonly List<List<Run>?> _lyricRomanCharacterRuns = new();
    private readonly List<TextAlignment> _lyricAlignments = new();
    private readonly List<StackPanel> _lineBackingPanels = new();
    private readonly List<List<List<Run>>> _lyricCharacterRuns = new();
    private readonly List<List<TextBlock?>> _lyricWordContainers = new();
    private readonly ScaleTransform _albumArtScale = new();

    private bool _animationsEnabled = true;
    private bool _centerActiveLyrics = true;
    private bool _alwaysOnTopEnabled = true;
    private bool _romanizationEnabled = true;
    private bool _translationEnabled;
    private bool _currentTrackHasWordSync;
    private bool _isCompactMode;
    private bool _syncingSettings;
    private double _defaultWindowWidth = 1120;
    private double _defaultWindowHeight = 740;
    private double _defaultWindowLeft;
    private double _defaultWindowTop;
    private WindowState _defaultWindowState = WindowState.Normal;
    private double _lyricBaseFontSize = 30;
    private string _selectedProvider = "Auto";
    private TimeSpan _lyricOffset = TimeSpan.Zero;
    private TrackInfo? _currentTrack;
    private TimeSpan EffectivePosition => _currentPosition + _lyricOffset;
    private TimeSpan _currentPosition = TimeSpan.Zero;
    private TimeSpan _positionAtLastSync = TimeSpan.Zero;
    private TimeSpan _currentDuration = TimeSpan.Zero;
    private TimeSpan _lastFrameTime = TimeSpan.Zero;
    private TimeSpan _lastMouseMoveTime = TimeSpan.Zero;
    private bool _controlsDimmed;
    private static readonly System.Windows.Media.Effects.DropShadowEffect ActiveLyricGlow = CreateActiveLyricGlow();

    private static System.Windows.Media.Effects.DropShadowEffect CreateActiveLyricGlow()
    {
        var effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Color.FromRgb(101, 242, 202),
            BlurRadius = 18,
            ShadowDepth = 0,
            Opacity = 0.28
        };
        effect.Freeze();
        return effect;
    }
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
        SidebarRomanizeCheckBox.IsChecked = true;
        SidebarTranslateCheckBox.IsChecked = false;
        ApplyTopmostState();
        AlbumArtImage.RenderTransform = _albumArtScale;
        AlbumArtImage.RenderTransformOrigin = new Point(0.5, 0.5);
        LyricsScrollViewer.SizeChanged += LyricsScrollViewer_SizeChanged;
        TimelineTrackGrid.SizeChanged += (_, _) => UpdateTimelineBar();
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        StateChanged += MainWindow_StateChanged;
        MouseMove += MainWindow_MouseMove;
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

    
            TitleBarBorder.Visibility = Visibility.Collapsed;
            TrackCardBorder.Visibility = Visibility.Collapsed;
            StageHeaderDock.Visibility = Visibility.Collapsed;

            TrackCardColumn.Width = new GridLength(0);
            MainContentGrid.Margin = new Thickness(18, 14, 18, 14);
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
            TrackCardBorder.Visibility = Visibility.Visible;
            StageHeaderDock.Visibility = Visibility.Visible;

            TrackCardColumn.Width = new GridLength(348);
            MainContentGrid.Margin = new Thickness(36, 12, 36, 24);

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

        for (int i = 0; i < _lyricTextBlocks.Count; i++)
        {
            TextBlock lyric = _lyricTextBlocks[i];
            TextAlignment align = compact
                ? TextAlignment.Center
                : (i < _lyricAlignments.Count ? _lyricAlignments[i] : TextAlignment.Left);
            lyric.TextAlignment = align;
            lyric.RenderTransformOrigin = GetTransformOriginForAlignment(align);
            if (i < _lyricRomanTextBlocks.Count && _lyricRomanTextBlocks[i] is TextBlock roman)
                roman.TextAlignment = align;
            if (i < _lyricTranslationTextBlocks.Count && _lyricTranslationTextBlocks[i] is TextBlock translation)
                translation.TextAlignment = align;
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
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(maximized ? "M 3,1 L 11,1 11,9 M 1,3 L 9,3 9,11 1,11 Z" : "M 1,1 L 11,1 11,11 1,11 Z"),
            Stroke = new SolidColorBrush(Color.FromRgb(215, 210, 229)),
            StrokeThickness = 1
        };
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
        catch (Exception)
        {
            PlaybackBadgeText.Text = "Detection error";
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

        // Gentle ambient drift runs at low cost on BitmapCache backdrop
        if (_animationsEnabled)
        {
            double t = now.TotalSeconds;
            AmbientWarmTransform.X = Math.Sin(t * 0.18) * 32;
            AmbientWarmTransform.Y = Math.Cos(t * 0.14) * 22;
            AmbientTealTransform.X = Math.Cos(t * 0.15) * 36;
            AmbientTealTransform.Y = Math.Sin(t * 0.12) * 20;
            AmbientIndigoTransform.X = Math.Sin(t * 0.13 + 1.4) * 28;
            AmbientIndigoTransform.Y = Math.Cos(t * 0.16 + 0.8) * 24;
        }

        bool shouldDim = !_isCompactMode && _isTrackPlaying &&
                         (now - _lastMouseMoveTime).TotalSeconds > 3.0;
        if (shouldDim != _controlsDimmed)
        {
            _controlsDimmed = shouldDim;
            StageHeaderDock.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(shouldDim ? 0.18 : 1.0, TimeSpan.FromMilliseconds(320))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                }
            );
        }
    }

    private void MainWindow_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _lastMouseMoveTime = _frameClock.Elapsed;
    }






    private async void ResyncLyricsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentTrack != null && HasTrackMetadata(_currentTrack))
        {
            await SearchLyricsAsync(_currentTrack);
        }
    }


    private void AutoScrollPillButton_Click(object sender, RoutedEventArgs e)
    {
        _centerActiveLyrics = !_centerActiveLyrics;
        SidebarCenterCheckBox.IsChecked = _centerActiveLyrics;
        AutoScrollPillText.Text = _centerActiveLyrics ? "Follow on" : "Follow off";
        if (!_centerActiveLyrics)
        {
            _isScrollAnimating = false;
        }
        else
        {
            CenterActiveLyric();
        }
    }

    private void CenterActiveButton_Click(object sender, RoutedEventArgs e)
    {
        CenterActiveLyric();
    }

    private void CycleFontSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _lyricBaseFontSize = _lyricBaseFontSize switch
        {
            < 36 => 36,
            < 42 => 42,
            _ => 30
        };

        foreach (TextBlock lyric in _lyricTextBlocks)
            lyric.FontSize = _lyricBaseFontSize;

        foreach (List<TextBlock?> lineWords in _lyricWordContainers)
        {
            foreach (TextBlock? wordBlock in lineWords)
            {
                if (wordBlock != null)
                    wordBlock.FontSize = _lyricBaseFontSize;
            }
        }

        foreach (TextBlock? roman in _lyricRomanTextBlocks)
        {
            if (roman != null)
                roman.FontSize = GetRomanFontSize();
        }

        foreach (TextBlock? translation in _lyricTranslationTextBlocks)
        {
            if (translation != null)
                translation.FontSize = GetTranslationFontSize();
        }

        foreach (BackingVocalVisual visual in _activeBackingVocalVisuals.Values)
        {
            visual.TextBlock.FontSize = Math.Max(13, _lyricBaseFontSize - 6);
            if (visual.RomanTextBlock != null)
                visual.RomanTextBlock.FontSize = GetBackingRomanFontSize();
        }

        CenterActiveLyric();
    }

    private void ProviderComboBox_DropDownOpened(
        object sender,
        EventArgs e)
    {
        if (ActualHeight <= 0 || ProviderComboBox.ActualHeight <= 0)
            return;

        Point comboBottom = ProviderComboBox.TranslatePoint(
            new Point(0, ProviderComboBox.ActualHeight),
            this
        );

        double availableBelow = ActualHeight - comboBottom.Y - 32;
        ProviderComboBox.MaxDropDownHeight = Math.Max(90, availableBelow);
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
            _romanizationEnabled = SidebarRomanizeCheckBox.IsChecked == true;
            _translationEnabled = SidebarTranslateCheckBox.IsChecked == true;
            ApplyTopmostState();
            ApplyRomanizationVisibility();
            ApplyTranslationVisibility();
            if (_translationEnabled && _lyricLines.Count > 0)
                _ = TranslateCurrentLinesIfNeededAsync();
            AutoScrollPillText.Text = _centerActiveLyrics
                ? "Follow on"
                : "Follow off";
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
                        if (!string.Equals(_selectedProvider, "Auto", StringComparison.Ordinal))
                        {
                            _selectedProvider = "Auto";
                            ProviderComboBox.SelectedIndex = 0;
                        }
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
                _lyricRomanTextBlocks.Clear();
                _lyricTranslationTextBlocks.Clear();
                _lyricRomanCharacterRuns.Clear();
                _lyricCharacterRuns.Clear();
                _lyricWordContainers.Clear();
                _activeLyricIndex = -1;
                _activeWordLineIndex = -1;
                _activeWordIndex = -1;

                LyricsPanel.Children.Clear();

                LyricsStatusText.Text = "Waiting for a song";

                ShowMessage(
                    "Play a song on Spotify to find its lyrics."
                );
            }
        }
        catch (Exception ex)
        {
            PlaybackBadgeText.Text = "Check failed";
            PlaybackBadgeText.ToolTip = ex.Message;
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
        _lyricRomanTextBlocks.Clear();
        _lyricTranslationTextBlocks.Clear();
        _lyricRomanCharacterRuns.Clear();
        _lyricCharacterRuns.Clear();
        _lyricWordContainers.Clear();
        _activeLyricIndex = -1;
        _activeWordLineIndex = -1;
        _activeWordIndex = -1;
        LyricsStatusText.Text = "Waiting for track details";
        ShowMessage(
            "Spotify is playing, but track details are not available yet."
        );
    }

    private void UpdateTrackUI(TrackInfo track)
    {
        PlaybackBadgeText.Text = !track.IsConnected ? "Spotify offline"
            : !HasTrackMetadata(track) ? "Detecting track"
            : track.IsPlaying ? "Spotify playing" : "Spotify paused";
        PlaybackDot.Fill = new SolidColorBrush(!track.IsConnected
            ? Color.FromRgb(139, 133, 163)
            : track.IsPlaying ? Color.FromRgb(101, 242, 202) : Color.FromRgb(170, 166, 186));
        if (!track.IsConnected)
        {
            UpdateAlbumArtwork(null);

            SongTitleText.Text = "No song playing";
            ArtistText.Text = "Waiting for Spotify...";
            AlbumText.Text = "";
            CompactSongTitleText.Text = "No song playing";
            CompactArtistText.Text = "Waiting for Spotify...";
            CompactTimestampText.Text = "00:00 / 00:00";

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
        _lyricRomanTextBlocks.Clear();
        _lyricTranslationTextBlocks.Clear();
        _lyricRomanCharacterRuns.Clear();
        _lyricCharacterRuns.Clear();
        _lyricWordContainers.Clear();
        LyricsPanel.Children.Clear();

        _activeLyricIndex = -1;
        _activeWordLineIndex = -1;
        _activeWordIndex = -1;

        LyricsStatusText.Text = "Finding lyrics";

        ShowMessage(
            "Please wait while LyricFlow searches for lyrics."
        );

        try
        {
            LyricsInfo? lyrics =
                await _lyricsService.GetLyricsAsync(track, _selectedProvider);

            if (lyrics == null)
            {
                LyricsStatusText.Text = "Lyrics unavailable";

                ShowMessage(
                    "Sorry, lyrics for this song could not be found."
                );

                return;
            }

            if (lyrics.IsInstrumental)
            {
                LyricsStatusText.Text = "Instrumental";

                ShowMessage(
                    "•••"
                );

                return;
            }

            if (lyrics.IsSynced)
            {
                List<LyricLine> allLines = lyrics.TimedLines.Count > 0
                    ? lyrics.TimedLines
                    : _lrcParser.Parse(lyrics.SyncedLyrics);

                _lyricLines = MergeDuplicateSimultaneousLines(
                    allLines
                        .Where(line => !line.IsBackingVocal)
                        .OrderBy(line => line.Timestamp)
                        .ToList()
                );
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
                    _lyricLines.All(LyricsInfo.HasCompleteWordTiming) ||
                    lyrics.WordSyncCoverage >= 0.5;
                _currentTrackHasWordSync = hasProviderWordTiming;

                int realLineCount = _lyricLines.Count;
                if (hasProviderWordTiming)
                {
                    AddEstimatedWordTiming(_lyricLines);
                }
                else
                {
                    foreach (LyricLine line in _lyricLines)
                        line.Words.Clear();
                }

                _lyricLines = InsertInstrumentalGapLines(_lyricLines, _backingVocalLines);

                if (_lyricLines.Count > 0)
                {
                    List<LyricLine> targetLines = _lyricLines;
                    List<LyricLine> allToRomanize = _backingVocalLines.Count > 0
                        ? targetLines.Concat(_backingVocalLines).ToList()
                        : targetLines;
                    if (_romanizationEnabled || _translationEnabled)
                    {
                        await Romanizer.RomanizeLinesAsync(
                            allToRomanize,
                            includeTranslation: _translationEnabled,
                            targetLanguage: "id");
                        if (!ReferenceEquals(_lyricLines, targetLines))
                            return;
                    }

                    LyricsStatusText.Text =
                        $"{lyrics.ProviderName} · {(hasProviderWordTiming ? "Word-Synced" : "Synced")} · {realLineCount} lines";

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
                LyricsStatusText.Text = $"{lyrics.ProviderName} · Plain";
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
        _lyricRomanTextBlocks.Clear();
        _lyricTranslationTextBlocks.Clear();
        _lyricRomanCharacterRuns.Clear();
        _lyricAlignments.Clear();
        _lineBackingPanels.Clear();
        _lyricCharacterRuns.Clear();
        _lyricWordContainers.Clear();

        List<TextAlignment> resolvedAlignments = ResolveLineAlignments(_lyricLines);

        for (int i = 0; i < _lyricLines.Count; i++)
        {
            LyricLine line = _lyricLines[i];
            TextAlignment lineAlignment = resolvedAlignments[i];
            TextAlignment displayAlignment = _isCompactMode ? TextAlignment.Center : lineAlignment;

            bool isDotGap = line.Text == "•••";
            TextBlock lyricText = new()
            {
                FontSize = isDotGap ? _lyricBaseFontSize + 6 : _lyricBaseFontSize,
                FontWeight = isDotGap ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = new SolidColorBrush(
                    GetThemeColor("LyricMutedBrush")
                ),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = displayAlignment,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = isDotGap ? new Thickness(8, 2, 8, 2) : new Thickness(8, 12, 8, 12),
                Opacity = isDotGap ? 0.0 : 0.74,
                Visibility = isDotGap ? Visibility.Collapsed : Visibility.Visible,
                RenderTransform = CreateLyricTransform(),
                RenderTransformOrigin = GetTransformOriginForAlignment(displayAlignment)
            };

            List<TextBlock?> wordContainers = new();
            List<List<Run>> lineCharacterRuns = line.Words.Count > 0
                ? BuildWordContainerRuns(lyricText, line.Words, out wordContainers)
                : new();

            if (line.Words.Count == 0)
            {
                lyricText.Text = line.Text;
            }

            string? romanText = !string.IsNullOrWhiteSpace(line.RomanizedText)
                ? line.RomanizedText.Trim()
                : Romanizer.Romanize(line.Text);

            TextBlock? romanBlock = null;
            List<Run>? romanRuns = null;
            if (!string.IsNullOrWhiteSpace(romanText) &&
                !string.Equals(romanText, line.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                romanBlock = new TextBlock
                {
                    FontSize = GetRomanFontSize(),
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = displayAlignment,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(8, -8, 8, 10),
                    Opacity = 0.78,
                    Visibility = _romanizationEnabled ? Visibility.Visible : Visibility.Collapsed
                };
                romanRuns = BuildPlainCharacterRuns(romanBlock, romanText);
            }

            TextBlock translationBlock = new()
            {
                Text = line.TranslatedText ?? "",
                FontSize = GetTranslationFontSize(),
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(165, 198, 212, 230)),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = displayAlignment,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(8, romanBlock != null ? -4 : -6, 8, 10),
                Opacity = 0.72,
                Visibility = _translationEnabled && !string.IsNullOrWhiteSpace(line.TranslatedText)
                    ? Visibility.Visible
                    : Visibility.Collapsed
            };

            StackPanel lineBackingPanel = new()
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(12, -2, 12, 4)
            };

            _lyricTextBlocks.Add(lyricText);
            _lyricRomanTextBlocks.Add(romanBlock);
            _lyricTranslationTextBlocks.Add(translationBlock);
            _lyricRomanCharacterRuns.Add(romanRuns);
            _lyricAlignments.Add(lineAlignment);
            _lineBackingPanels.Add(lineBackingPanel);
            _lyricCharacterRuns.Add(lineCharacterRuns);
            _lyricWordContainers.Add(wordContainers);
            LyricsPanel.Children.Add(lyricText);
            if (romanBlock != null)
                LyricsPanel.Children.Add(romanBlock);
            LyricsPanel.Children.Add(translationBlock);
            LyricsPanel.Children.Add(lineBackingPanel);
        }
        UpdateLyricInsets();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateLyricInsets));
    }

    private double GetRomanFontSize()
    {
        return Math.Max(12, Math.Round(_lyricBaseFontSize * 0.48));
    }

    private double GetBackingRomanFontSize()
    {
        return Math.Max(11, Math.Round(_lyricBaseFontSize * 0.40));
    }

    private double GetTranslationFontSize()
    {
        return Math.Max(12, Math.Round(_lyricBaseFontSize * 0.44));
    }

    private void ApplyTranslationVisibility()
    {
        for (int i = 0; i < _lyricTranslationTextBlocks.Count && i < _lyricLines.Count; i++)
        {
            TextBlock? translation = _lyricTranslationTextBlocks[i];
            if (translation == null)
                continue;

            string text = _lyricLines[i].TranslatedText ?? "";
            translation.Text = text;
            translation.Visibility = _translationEnabled && !string.IsNullOrWhiteSpace(text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private async Task TranslateCurrentLinesIfNeededAsync()
    {
        List<LyricLine> targetLines = _lyricLines;
        if (targetLines.Count == 0 ||
            targetLines.All(l => !string.IsNullOrWhiteSpace(l.TranslatedText)))
        {
            return;
        }

        await Translator.TranslateLinesAsync(targetLines, "id");
        if (!ReferenceEquals(_lyricLines, targetLines))
            return;

        ApplyTranslationVisibility();
        CenterActiveLyric();
    }

    private void ApplyRomanizationVisibility()
    {
        Visibility visibility = _romanizationEnabled ? Visibility.Visible : Visibility.Collapsed;
        foreach (TextBlock? roman in _lyricRomanTextBlocks)
        {
            if (roman != null)
                roman.Visibility = visibility;
        }

        foreach (BackingVocalVisual visual in _activeBackingVocalVisuals.Values)
        {
            if (visual.RomanTextBlock != null)
                visual.RomanTextBlock.Visibility = visibility;
        }
    }

    private static Point GetTransformOriginForAlignment(TextAlignment alignment)
    {
        return alignment switch
        {
            TextAlignment.Right => new Point(1, 0.5),
            TextAlignment.Center => new Point(0.5, 0.5),
            _ => new Point(0, 0.5)
        };
    }

    private static string[] ParseAgents(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent))
            return Array.Empty<string>();

        return agent.Split(new[] { ' ', ',', ';', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => a.ToLowerInvariant())
            .Distinct()
            .ToArray();
    }

    private static List<LyricLine> MergeDuplicateSimultaneousLines(List<LyricLine> lines)
    {
        if (lines.Count < 2)
            return lines;

        static string NormalizeLineKey(string text) =>
            Regex.Replace(text ?? "", @"[^\p{L}\p{N}]+", "").ToLowerInvariant();

        var merged = new List<LyricLine>(lines.Count);
        foreach (LyricLine line in lines)
        {
            string key = NormalizeLineKey(line.Text);
            bool combined = false;

            if (key.Length > 0)
            {
                for (int i = merged.Count - 1; i >= 0; i--)
                {
                    LyricLine existing = merged[i];
                    if ((line.Timestamp - existing.Timestamp).TotalMilliseconds > 1500)
                        break;

                    if (NormalizeLineKey(existing.Text) != key)
                        continue;

                    string[] aAgents = ParseAgents(existing.Agent);
                    string[] bAgents = ParseAgents(line.Agent);
                    string combinedAgents = string.Join(" ", aAgents.Concat(bAgents).Distinct());

                    TimeSpan existingEnd = existing.EndTimestamp > existing.Timestamp ? existing.EndTimestamp : existing.Timestamp;
                    TimeSpan lineEnd = line.EndTimestamp > line.Timestamp ? line.EndTimestamp : line.Timestamp;
                    TimeSpan mergedEnd = existingEnd >= lineEnd ? existingEnd : lineEnd;

                    if (line.Words.Count > existing.Words.Count)
                        existing.Words = line.Words;
                    existing.Timestamp = existing.Timestamp <= line.Timestamp ? existing.Timestamp : line.Timestamp;
                    existing.EndTimestamp = mergedEnd;
                    existing.Agent = combinedAgents;

                    combined = true;
                    break;
                }
            }

            if (!combined)
                merged.Add(line);
        }

        return merged;
    }

    private static List<TextAlignment> ResolveLineAlignments(List<LyricLine> lines)
    {
        var result = new List<TextAlignment>(lines.Count);
        if (lines.Count == 0)
            return result;

        var singleAgents = new List<string>();
        foreach (LyricLine line in lines)
        {
            string[] tokens = ParseAgents(line.Agent);
            foreach (string token in tokens)
            {
                if (!singleAgents.Contains(token))
                    singleAgents.Add(token);
            }
        }

        // Solo song (0 or 1 vocalist): keep standard left alignment
        if (singleAgents.Count < 2)
        {
            for (int i = 0; i < lines.Count; i++)
                result.Add(TextAlignment.Left);
            return result;
        }

        string primaryAgent = singleAgents[0];

        for (int i = 0; i < lines.Count; i++)
        {
            LyricLine line = lines[i];
            string[] tokens = ParseAgents(line.Agent);

            // Explicitly marked as multiple vocalists singing together
            if (tokens.Length >= 2)
            {
                result.Add(TextAlignment.Center);
                continue;
            }

            string currentAgent = tokens.Length == 1 ? tokens[0] : "";
            TimeSpan end = line.EndTimestamp > line.Timestamp
                ? line.EndTimestamp
                : (i + 1 < lines.Count ? lines[i + 1].Timestamp : line.Timestamp + TimeSpan.FromSeconds(4));

            // Check overlap with a different vocalist line
            bool overlapsOtherAgent = false;
            if (!string.IsNullOrEmpty(currentAgent))
            {
                for (int j = 0; j < lines.Count; j++)
                {
                    if (j == i) continue;
                    string[] otherTokens = ParseAgents(lines[j].Agent);
                    if (otherTokens.Length == 0) continue;
                    if (otherTokens.Length == 1 && otherTokens[0] == currentAgent) continue;

                    TimeSpan otherEnd = lines[j].EndTimestamp > lines[j].Timestamp
                        ? lines[j].EndTimestamp
                        : (j + 1 < lines.Count ? lines[j + 1].Timestamp : lines[j].Timestamp + TimeSpan.FromSeconds(4));

                    bool overlaps = lines[j].Timestamp < end && otherEnd > line.Timestamp;
                    if (overlaps && (otherEnd - lines[j].Timestamp).TotalMilliseconds > 250 &&
                        (Math.Min(end.TotalMilliseconds, otherEnd.TotalMilliseconds) - Math.Max(line.Timestamp.TotalMilliseconds, lines[j].Timestamp.TotalMilliseconds)) > 250)
                    {
                        overlapsOtherAgent = true;
                        break;
                    }
                }
            }

            if (overlapsOtherAgent)
            {
                result.Add(TextAlignment.Center);
            }
            else if (string.IsNullOrEmpty(currentAgent) || currentAgent == primaryAgent)
            {
                result.Add(TextAlignment.Left);
            }
            else
            {
                result.Add(TextAlignment.Right);
            }
        }

        return result;
    }

    private static List<List<Run>> BuildWordContainerRuns(
        TextBlock target,
        List<LyricWord> words,
        out List<TextBlock?> wordContainers)
    {
        List<List<Run>> lineCharacterRuns = new(words.Count);
        wordContainers = new List<TextBlock?>(words.Count);

        foreach (LyricWord word in words)
        {
            string raw = word.Text ?? "";
            if (string.IsNullOrWhiteSpace(raw))
            {
                Run spaceRun = new(raw);
                target.Inlines.Add(spaceRun);
                lineCharacterRuns.Add(new List<Run> { spaceRun });
                wordContainers.Add(null);
                continue;
            }

            string trimmedEnd = raw.TrimEnd();
            string trailingSpace = raw[trimmedEnd.Length..];

            TransformGroup wordTransform = new();
            wordTransform.Children.Add(new ScaleTransform(1.0, 1.0));
            wordTransform.Children.Add(new TranslateTransform(0.0, 0.0));

            TextBlock wordBlock = new()
            {
                FontSize = target.FontSize,
                FontWeight = target.FontWeight,
                TextWrapping = TextWrapping.NoWrap,
                RenderTransform = wordTransform,
                RenderTransformOrigin = new Point(0.5, 0.55)
            };

            List<Run> characterRuns = new();
            TextElementEnumerator characters =
                StringInfo.GetTextElementEnumerator(trimmedEnd);

            while (characters.MoveNext())
            {
                Run characterRun = new((string)characters.Current!);
                characterRuns.Add(characterRun);
                wordBlock.Inlines.Add(characterRun);
            }

            InlineUIContainer container = new(wordBlock)
            {
                BaselineAlignment = BaselineAlignment.Baseline
            };
            target.Inlines.Add(container);

            if (!string.IsNullOrEmpty(trailingSpace))
            {
                target.Inlines.Add(new Run(trailingSpace));
            }

            lineCharacterRuns.Add(characterRuns);
            wordContainers.Add(wordBlock);
        }

        return lineCharacterRuns;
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
                    TextBlock? roman = i < _lyricRomanTextBlocks.Count ? _lyricRomanTextBlocks[i] : null;
                    TextBlock? translation = i < _lyricTranslationTextBlocks.Count ? _lyricTranslationTextBlocks[i] : null;
                    int distance = _activeLyricIndex >= 0 ? Math.Abs(i - _activeLyricIndex) : 1;

                    bool isDotGap = i < _lyricLines.Count && _lyricLines[i].Text == "•••";
                    if (i == _activeLyricIndex)
                    {
                        if (isDotGap)
                            lyric.Visibility = Visibility.Visible;
                        lyric.Foreground = GetThemeBrush(_currentTrackHasWordSync || isDotGap ? "ActiveLyricPendingBrush" : "LyricPastBrush");
                        AnimateLyricLine(lyric, isActive: true, distance: 0);
                        if (roman != null)
                        {
                            roman.Foreground = new SolidColorBrush(_currentTrackHasWordSync
                                ? Color.FromArgb(115, 255, 255, 255)
                                : Color.FromArgb(232, 255, 255, 255));
                            roman.Opacity = 0.96;
                            roman.Effect = null;
                        }
                        if (translation != null)
                        {
                            translation.Opacity = 0.92;
                        }
                    }
                    else
                    {
                        lyric.Foreground = GetThemeBrush("LyricMutedBrush");
                        if (isDotGap)
                        {
                            if (i == previousActiveIndex)
                            {
                                AnimateDotGapOut(lyric, i);
                            }
                            else
                            {
                                ResetLyricLineState(lyric, isActive: false, distance: 99);
                                lyric.Visibility = Visibility.Collapsed;
                            }
                        }
                        else if (i == previousActiveIndex)
                        {
                            AnimateLyricLine(lyric, isActive: false, distance: distance);
                        }
                        else
                        {
                            ResetLyricLineState(lyric, isActive: false, distance: distance);
                        }

                        if (roman != null)
                        {
                            double romanOpacity = distance switch
                            {
                                1 => 0.56,
                                2 => 0.36,
                                _ => 0.24
                            };
                            roman.Foreground = new SolidColorBrush(Color.FromArgb(118, 255, 255, 255));
                            roman.Opacity = romanOpacity;
                            roman.Effect = distance is >= 1 and <= 2
                                ? CreateDepthBlur(distance * 0.85)
                                : null;
                        }
                        if (translation != null)
                        {
                            translation.Opacity = distance switch
                            {
                                1 => 0.52,
                                2 => 0.34,
                                _ => 0.22
                            };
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

    private static List<LyricLine> InsertInstrumentalGapLines(
        List<LyricLine> mainLines,
        List<LyricLine> backingVocals)
    {
        if (mainLines.Count == 0)
            return mainLines;

        static bool HasBackingInGap(List<LyricLine> bgs, TimeSpan start, TimeSpan end)
        {
            for (int i = 0; i < bgs.Count; i++)
            {
                LyricLine bg = bgs[i];
                TimeSpan bgEnd = bg.EndTimestamp > bg.Timestamp ? bg.EndTimestamp : bg.Timestamp + TimeSpan.FromSeconds(2);
                if (bg.Timestamp < end && bgEnd > start)
                    return true;
            }
            return false;
        }

        static LyricLine CreateDotGapLine(TimeSpan start, TimeSpan end)
        {
            TimeSpan total = end - start;
            if (total < TimeSpan.FromSeconds(1.2))
                total = TimeSpan.FromSeconds(1.2);
            TimeSpan perDot = TimeSpan.FromTicks(total.Ticks / 3);
            TimeSpan w0 = start;
            TimeSpan w1 = start + perDot;
            TimeSpan w2 = w1 + perDot;

            return new LyricLine
            {
                Timestamp = start,
                EndTimestamp = end,
                Text = "•••",
                Words = new List<LyricWord>
                {
                    new() { Timestamp = w0, Duration = perDot, Text = "•" },
                    new() { Timestamp = w1, Duration = perDot, Text = "•" },
                    new() { Timestamp = w2, Duration = end - w2, Text = "•" }
                }
            };
        }

        List<LyricLine> result = new(mainLines.Count + 4);

        // Intro instrumental gap before first lyric line
        TimeSpan firstStart = mainLines[0].Timestamp;
        if (firstStart >= TimeSpan.FromSeconds(4.0) &&
            !HasBackingInGap(backingVocals, TimeSpan.Zero, firstStart - TimeSpan.FromSeconds(0.5)))
        {
            TimeSpan gapStart = TimeSpan.FromSeconds(0.3);
            TimeSpan gapEnd = firstStart - TimeSpan.FromSeconds(0.25);
            if (gapEnd - gapStart >= TimeSpan.FromSeconds(2.0))
            {
                result.Add(CreateDotGapLine(gapStart, gapEnd));
            }
        }

        for (int i = 0; i < mainLines.Count; i++)
        {
            LyricLine current = mainLines[i];
            result.Add(current);

            if (i + 1 >= mainLines.Count)
                continue;

            LyricLine next = mainLines[i + 1];
            TimeSpan currentEnd = current.EndTimestamp > current.Timestamp
                ? current.EndTimestamp
                : current.Timestamp + TimeSpan.FromSeconds(4.0);

            double gapSeconds = (next.Timestamp - currentEnd).TotalSeconds;
            if (gapSeconds >= 5.5 &&
                !HasBackingInGap(backingVocals, currentEnd, next.Timestamp - TimeSpan.FromSeconds(0.3)))
            {
                TimeSpan gapStart = currentEnd + TimeSpan.FromSeconds(0.5);
                TimeSpan gapEnd = next.Timestamp - TimeSpan.FromSeconds(0.25);
                if (gapEnd - gapStart >= TimeSpan.FromSeconds(2.5))
                {
                    result.Add(CreateDotGapLine(gapStart, gapEnd));
                }
            }
        }

        return result;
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
                int hostIndex = _lineBackingPanels.IndexOf((StackPanel)hostPanel);
                TextAlignment bgAlign = _isCompactMode
                    ? TextAlignment.Center
                    : (hostIndex >= 0 && hostIndex < _lyricAlignments.Count ? _lyricAlignments[hostIndex] : TextAlignment.Left);
                HorizontalAlignment bgHoriz = bgAlign switch
                {
                    TextAlignment.Right => HorizontalAlignment.Right,
                    TextAlignment.Center => HorizontalAlignment.Center,
                    _ => HorizontalAlignment.Left
                };
                Thickness bgMargin = bgAlign switch
                {
                    TextAlignment.Right => new Thickness(0, 2, 12, 4),
                    TextAlignment.Center => new Thickness(0, 2, 0, 4),
                    _ => new Thickness(12, 2, 0, 4)
                };

                TranslateTransform translate = new(0, 10);
                ScaleTransform layoutScale = new(0.95, 0.95);
                var transformGroup = new TransformGroup();
                transformGroup.Children.Add(layoutScale);
                transformGroup.Children.Add(translate);

                TextBlock textBlock = new()
                {
                    FontSize = Math.Max(13, _lyricBaseFontSize - 6),
                    FontStyle = FontStyles.Italic,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(Color.FromRgb(110, 127, 145)),
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = bgAlign,
                    HorizontalAlignment = bgHoriz,
                    Margin = bgMargin,
                    Opacity = 0,
                    RenderTransform = transformGroup,
                    RenderTransformOrigin = GetTransformOriginForAlignment(bgAlign)
                };

                List<List<Run>> wordRuns = activeLine.Words.Count > 0
                    ? BuildCharacterRuns(textBlock, activeLine.Words)
                    : new();

                if (activeLine.Words.Count == 0)
                {
                    textBlock.Text = activeLine.Text;
                }

                string? bgRomanText = !string.IsNullOrWhiteSpace(activeLine.RomanizedText)
                    ? activeLine.RomanizedText.Trim()
                    : Romanizer.Romanize(activeLine.Text);

                TextBlock? bgRomanBlock = null;
                List<Run>? bgRomanRuns = null;
                if (!string.IsNullOrWhiteSpace(bgRomanText) &&
                    !string.Equals(bgRomanText, activeLine.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    bgRomanBlock = new TextBlock
                    {
                        FontSize = GetBackingRomanFontSize(),
                        FontStyle = FontStyles.Italic,
                        FontWeight = FontWeights.Normal,
                        Foreground = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)),
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = bgAlign,
                        HorizontalAlignment = bgHoriz,
                        Margin = new Thickness(bgMargin.Left, -2, bgMargin.Right, 4),
                        Opacity = 0.80,
                        Visibility = _romanizationEnabled ? Visibility.Visible : Visibility.Collapsed
                    };
                    bgRomanRuns = BuildPlainCharacterRuns(bgRomanBlock, bgRomanText);
                }

                StackPanel bgStack = new()
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                bgStack.Children.Add(textBlock);
                if (bgRomanBlock != null)
                    bgStack.Children.Add(bgRomanBlock);

                Border container = new()
                {
                    Child = bgStack,
                    ClipToBounds = true
                };

                visual = new BackingVocalVisual(container, textBlock, bgRomanBlock, translate, layoutScale, hostPanel, wordRuns, bgRomanRuns);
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
            if (visual.RomanRuns is { Count: > 0 })
            {
                UpdateBackingVocalRomanSweep(activeLine, visual);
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

        Color baseColor = Color.FromRgb(110, 127, 145);
        Color activeColor = Color.FromRgb(101, 242, 202);
        Color pastColor = Color.FromRgb(206, 188, 255);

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

            int glyphCount = 0;
            for (int idx = 0; idx < chars.Count; idx++)
            {
                if (!string.IsNullOrWhiteSpace(chars[idx].Text))
                    glyphCount++;
            }
            if (glyphCount == 0)
                continue;

            const double feather = 1.6;
            double sweepPos = progress * (glyphCount - 1 + feather);

            int glyphPos = 0;
            for (int idx = 0; idx < chars.Count; idx++)
            {
                if (string.IsNullOrWhiteSpace(chars[idx].Text))
                    continue;

                double t = Math.Clamp((sweepPos - glyphPos) / feather, 0, 1);
                double eased = t * t * (3 - 2 * t);
                Color color = eased >= 1 || progress >= 1
                    ? activeColor
                    : eased <= 0
                        ? baseColor
                        : InterpolateColor(baseColor, activeColor, eased);

                SetCharacterColor(chars[idx], color);
                glyphPos++;
            }
        }
    }

    private void UpdateBackingVocalRomanSweep(LyricLine line, BackingVocalVisual visual)
    {
        if (!_romanizationEnabled || visual.RomanRuns is not { Count: > 0 } romanRuns)
            return;

        TimeSpan totalDuration = line.EndTimestamp > line.Timestamp
            ? line.EndTimestamp - line.Timestamp
            : TimeSpan.FromSeconds(2);
        double progress = totalDuration > TimeSpan.Zero
            ? Math.Clamp((EffectivePosition - line.Timestamp).TotalMilliseconds / totalDuration.TotalMilliseconds, 0, 1)
            : 0;

        Color bright = Color.FromArgb(232, 255, 255, 255);
        Color dark = Color.FromArgb(102, 255, 255, 255);
        const double feather = 2.6;
        double sweepPos = progress * (romanRuns.Count - 1 + feather);

        for (int i = 0; i < romanRuns.Count; i++)
        {
            Run run = romanRuns[i];
            if (string.IsNullOrWhiteSpace(run.Text))
                continue;

            double t = Math.Clamp((sweepPos - i) / feather, 0, 1);
            double eased = t * t * (3 - 2 * t);
            Color color = eased >= 1 || progress >= 1
                ? bright
                : eased <= 0
                    ? dark
                    : InterpolateColor(dark, bright, eased);

            SetCharacterColor(run, color);
        }
    }

    private void AnimateDotGapOut(TextBlock lyric, int lineIndex)
    {
        if (!_animationsEnabled)
        {
            ResetLyricLineState(lyric, isActive: false, distance: 99);
            lyric.Visibility = Visibility.Collapsed;
            return;
        }

        TimeSpan duration = TimeSpan.FromMilliseconds(340);
        CubicEase easing = new() { EasingMode = EasingMode.EaseOut };

        double removedHeight = lyric.ActualHeight;
        DoubleAnimation fadeOut = new(0.0, duration) { EasingFunction = easing };
        fadeOut.Completed += (_, _) =>
        {
            if (_activeLyricIndex != lineIndex)
            {
                lyric.Visibility = Visibility.Collapsed;
                if (removedHeight > 0)
                    ShiftLinesBelowHostSmoothly(lyric, removedHeight);
            }
        };

        lyric.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        if (lyric.RenderTransform is TransformGroup transform &&
            transform.Children[0] is ScaleTransform scale &&
            transform.Children[1] is TranslateTransform translate)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, duration) { EasingFunction = easing });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, duration) { EasingFunction = easing });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, duration) { EasingFunction = easing });
        }
    }

    private void ShiftLinesBelowHostSmoothly(UIElement hostElement, double fromOffsetY)
    {
        if (!_animationsEnabled || Math.Abs(fromOffsetY) < 0.5)
            return;

        int hostIdx = LyricsPanel.Children.IndexOf(hostElement);
        if (hostIdx < 0)
            return;

        TimeSpan duration = TimeSpan.FromMilliseconds(340);
        CubicEase easing = new() { EasingMode = EasingMode.EaseOut };

        for (int i = hostIdx + 1; i < LyricsPanel.Children.Count; i++)
        {
            if (LyricsPanel.Children[i] is not UIElement element)
                continue;

            TranslateTransform? translate = null;
            if (element.RenderTransform is TranslateTransform direct)
            {
                translate = direct;
            }
            else if (element.RenderTransform is TransformGroup group)
            {
                translate = group.Children.OfType<TranslateTransform>().FirstOrDefault();
            }
            else if (element.RenderTransform == null || element.RenderTransform == Transform.Identity)
            {
                translate = new TranslateTransform();
                element.RenderTransform = translate;
            }

            if (translate == null)
                continue;

            double startY = translate.Y + fromOffsetY;
            translate.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(startY, 0, duration)
                {
                    EasingFunction = easing,
                    FillBehavior = FillBehavior.Stop
                }
            );
            translate.Y = 0;
        }
    }

    private void AnimateBackingVocalIn(BackingVocalVisual visual)
    {
        const double targetOpacity = 0.85;
        visual.Container.BeginAnimation(FrameworkElement.HeightProperty, null);
        visual.Container.Height = double.NaN;

        if (!_animationsEnabled)
        {
            visual.Container.BeginAnimation(UIElement.OpacityProperty, null);
            visual.Container.Opacity = 1.0;
            visual.TextBlock.BeginAnimation(UIElement.OpacityProperty, null);
            visual.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            visual.LayoutScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            visual.LayoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            visual.TextBlock.Opacity = targetOpacity;
            if (visual.RomanTextBlock != null)
            {
                visual.RomanTextBlock.BeginAnimation(UIElement.OpacityProperty, null);
                visual.RomanTextBlock.Opacity = 0.80;
            }
            visual.Translate.Y = 0;
            visual.LayoutScale.ScaleX = 1;
            visual.LayoutScale.ScaleY = 1;
            return;
        }

        // Pure GPU fade-in matching AnimateBackingVocalOut.
        TimeSpan duration = TimeSpan.FromMilliseconds(360);
        CubicEase easing = new() { EasingMode = EasingMode.EaseOut };

        visual.TextBlock.Opacity = targetOpacity;
        if (visual.RomanTextBlock != null)
            visual.RomanTextBlock.Opacity = 0.80;

        visual.Container.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = easing }
        );
        visual.LayoutScale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.95, 1, duration) { EasingFunction = easing }
        );
        visual.LayoutScale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.95, 1, duration) { EasingFunction = easing }
        );
        visual.Translate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, duration) { EasingFunction = easing }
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

        // Pure GPU fade-out (no per-frame Height/layout thrashing against BlurEffect lines below).
        TimeSpan fadeDuration = TimeSpan.FromMilliseconds(360);
        CubicEase fadeEase = new() { EasingMode = EasingMode.EaseOut };

        double removedHeight = visual.Container.ActualHeight;
        DoubleAnimation fadeOut = new(0, fadeDuration) { EasingFunction = fadeEase };
        fadeOut.Completed += (_, _) =>
        {
            if (visual.IsRemoving)
            {
                visual.HostPanel.Children.Remove(visual.Container);
                _activeBackingVocalVisuals.Remove(line);
                if (removedHeight > 0)
                    ShiftLinesBelowHostSmoothly(visual.HostPanel, removedHeight);
                if (removedHeight > 0 && _centerActiveLyrics)
                    CenterActiveLyric();
            }
        };

        visual.LayoutScale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.95, fadeDuration) { EasingFunction = fadeEase }
        );
        visual.LayoutScale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.95, fadeDuration) { EasingFunction = fadeEase }
        );
        visual.Container.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        visual.Translate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(6, fadeDuration) { EasingFunction = fadeEase }
        );
    }

    private void ClearBackingVocals()
    {
        foreach (BackingVocalVisual visual in _activeBackingVocalVisuals.Values)
        {
            visual.IsRemoving = false;
            visual.TextBlock.BeginAnimation(UIElement.OpacityProperty, null);
            visual.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            visual.LayoutScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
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
            TextBlock? romanTextBlock,
            TranslateTransform translate,
            ScaleTransform layoutScale,
            Panel hostPanel,
            List<List<Run>> wordRuns,
            List<Run>? romanRuns)
        {
            Container = container;
            TextBlock = textBlock;
            RomanTextBlock = romanTextBlock;
            Translate = translate;
            LayoutScale = layoutScale;
            HostPanel = hostPanel;
            WordRuns = wordRuns;
            RomanRuns = romanRuns;
        }

        public Border Container { get; }
        public TextBlock TextBlock { get; }
        public TextBlock? RomanTextBlock { get; }
        public TranslateTransform Translate { get; }
        public ScaleTransform LayoutScale { get; }
        public Panel HostPanel { get; }
        public List<List<Run>> WordRuns { get; }
        public List<Run>? RomanRuns { get; }
        public bool IsRemoving { get; set; }
    }

    private void UpdatePlaybackPosition()
    {
        UpdatePositionFromClock();

        CurrentTimeText.Text = _currentPosition.ToString(@"mm\:ss");
        TotalTimeText.Text = _currentDuration.ToString(@"mm\:ss");
        CompactTimestampText.Text = $"{_currentPosition:mm\\:ss} / {_currentDuration:mm\\:ss}";
        UpdateTimelineBar();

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
        double thumbSize = TimelineThumb.Width > 0 ? TimelineThumb.Width : 12;
        double fillWidth = trackWidth * ratio;
        double maxLeft = Math.Max(0, trackWidth - thumbSize);
        TimelineFillBar.Width = fillWidth;
        TimelineThumb.Margin = new Thickness(Math.Clamp(fillWidth - thumbSize / 2, 0, maxLeft), 0, 0, 0);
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
        int prevWordIndex = _activeWordIndex;

        bool wordChanged =
            lineIndex != _activeWordLineIndex ||
            wordIndex != _activeWordIndex;

        if (wordChanged)
        {
            _activeWordLineIndex = lineIndex;
            _activeWordIndex = wordIndex;

            if (prevLineIndex >= 0 &&
                prevWordIndex >= 0 &&
                prevLineIndex < _lyricWordContainers.Count &&
                prevWordIndex < _lyricWordContainers[prevLineIndex].Count &&
                _lyricWordContainers[prevLineIndex][prevWordIndex] is TextBlock prevWordBlock)
            {
                ResetWordContainerTransform(prevWordBlock, animate: _animationsEnabled && prevLineIndex == lineIndex);
            }

            if (prevLineIndex >= 0 &&
                prevLineIndex != lineIndex &&
                prevLineIndex < _lyricWordContainers.Count)
            {
                foreach (TextBlock? wb in _lyricWordContainers[prevLineIndex])
                {
                    if (wb != null)
                        ResetWordContainerTransform(wb, animate: false);
                }
            }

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

                if (prevLineIndex < _lyricRomanCharacterRuns.Count &&
                    _lyricRomanCharacterRuns[prevLineIndex] is List<Run> prevRomanRuns)
                {
                    foreach (Run character in prevRomanRuns)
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
                            : "ActiveLyricPendingBrush"
                    );
                    foreach (Run character in words[j])
                    {
                        SetCharacterColor(character, targetColor);
                    }
                }
            }
        }

        UpdateWordSweep(lineIndex, wordIndex);
        if (_currentTrackHasWordSync)
            UpdateRomanizationSweep(lineIndex, wordIndex);
    }

    private static List<Run> BuildPlainCharacterRuns(TextBlock textBlock, string text)
    {
        List<Run> runs = new(text.Length);
        textBlock.Inlines.Clear();

        foreach (char c in text)
        {
            Run run = new(c.ToString());
            textBlock.Inlines.Add(run);
            runs.Add(run);
        }

        return runs;
    }

    private void UpdateRomanizationSweep(int lineIndex, int wordIndex)
    {
        if (!_romanizationEnabled ||
            lineIndex < 0 ||
            lineIndex >= _lyricLines.Count ||
            lineIndex >= _lyricRomanCharacterRuns.Count)
        {
            return;
        }

        List<Run>? romanRuns = _lyricRomanCharacterRuns[lineIndex];
        if (romanRuns == null || romanRuns.Count == 0)
            return;

        double lineProgress;
        LyricLine line = _lyricLines[lineIndex];
        if (line.Words.Count > 0 && wordIndex >= 0 && wordIndex < line.Words.Count)
        {
            double wordProgress = GetWordProgress(lineIndex, wordIndex, line.Words[wordIndex]);
            lineProgress = Math.Clamp((wordIndex + wordProgress) / line.Words.Count, 0, 1);
        }
        else if (line.EndTimestamp > line.Timestamp)
        {
            double elapsed = (EffectivePosition - line.Timestamp).TotalMilliseconds;
            double duration = (line.EndTimestamp - line.Timestamp).TotalMilliseconds;
            lineProgress = Math.Clamp(elapsed / duration, 0, 1);
        }
        else
        {
            lineProgress = 0;
        }

        Color bright = Color.FromArgb(245, 255, 255, 255);
        Color dark = Color.FromArgb(115, 255, 255, 255);
        const double feather = 2.6;
        double sweepPos = lineProgress * (romanRuns.Count - 1 + feather);

        for (int i = 0; i < romanRuns.Count; i++)
        {
            Run run = romanRuns[i];
            if (string.IsNullOrWhiteSpace(run.Text))
                continue;

            double t = Math.Clamp((sweepPos - i) / feather, 0, 1);
            double eased = t * t * (3 - 2 * t);
            Color color = eased >= 1 || lineProgress >= 1
                ? bright
                : eased <= 0
                    ? dark
                    : InterpolateColor(dark, bright, eased);

            SetCharacterColor(run, color);
        }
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
        int glyphCount = 0;
        for (int idx = 0; idx < characters.Count; idx++)
        {
            if (!string.IsNullOrWhiteSpace(characters[idx].Text))
                glyphCount++;
        }
        if (glyphCount == 0)
            return;

        Color bright = GetThemeColor("LyricPastBrush");
        Color dark = GetThemeColor("ActiveLyricPendingBrush");
        const double feather = 2.1;
        double sweepPos = progress * (glyphCount - 1 + feather);

        int glyphPos = 0;
        for (int idx = 0; idx < characters.Count; idx++)
        {
            if (string.IsNullOrWhiteSpace(characters[idx].Text))
                continue;

            double t = Math.Clamp((sweepPos - glyphPos) / feather, 0, 1);
            double eased = t * t * (3 - 2 * t);
            Color color = eased >= 1 || progress >= 1
                ? bright
                : eased <= 0
                    ? dark
                    : InterpolateColor(dark, bright, eased);

            SetCharacterColor(characters[idx], color);
            glyphPos++;
        }

        if (_animationsEnabled &&
            lineIndex < _lyricWordContainers.Count &&
            wordIndex < _lyricWordContainers[lineIndex].Count &&
            _lyricWordContainers[lineIndex][wordIndex] is TextBlock activeWordBlock &&
            activeWordBlock.RenderTransform is TransformGroup wordTransform &&
            wordTransform.Children[0] is ScaleTransform wordScale &&
            wordTransform.Children[1] is TranslateTransform wordTranslate)
        {
            bool isDotLine = _lyricLines[lineIndex].Text == "•••";
            double wordMs = word.Duration.TotalMilliseconds;
            double sustainBoost = wordMs > 0 ? Math.Clamp((wordMs - 250.0) / 700.0, 0.0, 0.65) : 0.15;
            double maxLift = isDotLine ? 7.0 : (2.2 + 1.1 * sustainBoost);
            double maxScaleYBoost = 0.16 + 0.06 * sustainBoost;
            double maxScaleXBoost = 0.09 + 0.04 * sustainBoost;

            // Calm, non-bouncy emphasis curve: smooth rise, steady hold, gentle ease back
            double p = Math.Clamp(progress, 0, 1);
            double emphasize;
            if (p < 0.25)
            {
                double u = p / 0.25;
                emphasize = u * u * (3 - 2 * u);
            }
            else if (p <= 0.78)
            {
                emphasize = 1.0;
            }
            else
            {
                double u = (p - 0.78) / 0.22;
                double ease = u * u * (3 - 2 * u);
                emphasize = 1.0 - 0.65 * ease;
            }

            double targetY = -maxLift * emphasize;
            double targetScaleX = 1.0 + maxScaleXBoost * emphasize;
            double targetScaleY = 1.0 + maxScaleYBoost * emphasize;

            wordTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            wordScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            wordScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            const double smooth = 0.22;
            wordTranslate.Y += (targetY - wordTranslate.Y) * smooth;
            wordScale.ScaleX += (targetScaleX - wordScale.ScaleX) * smooth;
            wordScale.ScaleY += (targetScaleY - wordScale.ScaleY) * smooth;
        }
    }

    private static void ResetWordContainerTransform(TextBlock wordBlock, bool animate)
    {
        if (wordBlock.RenderTransform is not TransformGroup transform ||
            transform.Children[0] is not ScaleTransform scale ||
            transform.Children[1] is not TranslateTransform translate)
        {
            return;
        }

        if (!animate)
        {
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.Y = 0;
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            return;
        }

        TimeSpan duration = TimeSpan.FromMilliseconds(220);
        CubicEase easing = new() { EasingMode = EasingMode.EaseOut };

        translate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(translate.Y, 0, duration) { EasingFunction = easing }
        );
        scale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(scale.ScaleX, 1.0, duration) { EasingFunction = easing }
        );
        scale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(scale.ScaleY, 1.0, duration) { EasingFunction = easing }
        );
    }

    private static Color InterpolateColor(
        Color from,
        Color to,
        double progress)
    {
        byte alpha = (byte)Math.Round(from.A + (to.A - from.A) * progress);
        byte red = (byte)Math.Round(from.R + (to.R - from.R) * progress);
        byte green = (byte)Math.Round(from.G + (to.G - from.G) * progress);
        byte blue = (byte)Math.Round(from.B + (to.B - from.B) * progress);
        return Color.FromArgb(alpha, red, green, blue);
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
        Color warm = Color.FromRgb(117, 99, 165);
        Color teal = Color.FromRgb(68, 106, 120);
        Color indigo = Color.FromRgb(91, 83, 147);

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

        byte accentRed = (byte)Math.Round(warm.R * 0.72 + indigo.R * 0.28);
        byte accentGreen = (byte)Math.Round(warm.G * 0.72 + indigo.G * 0.28);
        byte accentBlue = (byte)Math.Round(warm.B * 0.72 + indigo.B * 0.28);
        Color accent = Color.FromRgb(accentRed, accentGreen, accentBlue);

        Color lyricAccent = Color.FromRgb(
            (byte)Math.Min(255, accent.R * 0.45 + 170),
            (byte)Math.Min(255, accent.G * 0.45 + 170),
            (byte)Math.Min(255, accent.B * 0.45 + 170)
        );
        Color accentText = Color.FromRgb(
            (byte)Math.Min(255, lyricAccent.R + 18),
            (byte)Math.Min(255, lyricAccent.G + 18),
            (byte)Math.Min(255, lyricAccent.B + 18)
        );

        AnimateThemeBrush("AccentEmeraldBrush", accent);
        AnimateThemeBrush("AccentCyanBrush", accent);
        AnimateThemeBrush("AccentTextBrush", accentText);
        AnimateThemeBrush("LyricPastBrush", lyricAccent);
        AnimateThemeBrush("AccentSurfaceBrush", Color.FromArgb(0x30, accent.R, accent.G, accent.B));
        AnimateThemeBrush("ReadyStatusBrush", accentText);
    }

    private void AnimateThemeBrush(string key, Color targetColor)
    {
        if (FindResource(key) is not SolidColorBrush brush)
            return;

        if (!_animationsEnabled)
        {
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            brush.Color = targetColor;
            return;
        }

        brush.BeginAnimation(
            SolidColorBrush.ColorProperty,
            new ColorAnimation(targetColor, TimeSpan.FromMilliseconds(750))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            }
        );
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

    private static TransformGroup CreateLyricTransform()
    {
        TransformGroup transform = new();
        transform.Children.Add(new ScaleTransform(0.96, 0.96));
        transform.Children.Add(new TranslateTransform());
        return transform;
    }

    private static double GetDepthOpacity(int distance)
    {
        if (distance >= 99)
            return 0.0;

        return distance switch
        {
            0 => 1.0,
            1 => 0.62,
            2 => 0.42,
            3 => 0.28,
            _ => 0.22
        };
    }

    private static readonly DropShadowEffect SharedActiveGlowEffect = CreateFrozenActiveGlowEffect();
    private static readonly Dictionary<int, BlurEffect> SharedDepthBlurs = new();

    private static DropShadowEffect CreateFrozenActiveGlowEffect()
    {
        DropShadowEffect effect = new()
        {
            ShadowDepth = 0,
            BlurRadius = 14,
            Color = Colors.White,
            Opacity = 0.36,
            RenderingBias = RenderingBias.Performance
        };
        effect.Freeze();
        return effect;
    }

    private static DropShadowEffect CreateActiveGlowEffect()
    {
        return SharedActiveGlowEffect;
    }

    private static BlurEffect CreateDepthBlur(double radius)
    {
        int key = (int)Math.Round(radius * 20);
        if (SharedDepthBlurs.TryGetValue(key, out BlurEffect? cached))
            return cached;

        BlurEffect effect = new()
        {
            Radius = radius,
            RenderingBias = RenderingBias.Performance
        };
        effect.Freeze();
        SharedDepthBlurs[key] = effect;
        return effect;
    }

    private void AnimateLyricLine(TextBlock lyric, bool isActive, int distance = 0)
    {
        if (!_animationsEnabled)
        {
            ResetLyricLineState(lyric, isActive, distance);
            return;
        }

        if (lyric.RenderTransform is not TransformGroup transform ||
            transform.Children[0] is not ScaleTransform scale ||
            transform.Children[1] is not TranslateTransform translate)
            return;

        double targetScale = isActive ? 1.02 : 0.96;
        double targetOpacity = GetDepthOpacity(isActive ? 0 : distance);
        double targetY = isActive ? -2.5 : 0;
        TimeSpan duration = TimeSpan.FromMilliseconds(isActive ? 440 : 360);
        CubicEase easing = new()
        {
            EasingMode = EasingMode.EaseOut
        };

        double fromY = translate.HasAnimatedProperties
            ? translate.Y
            : isActive ? 10 : -2.5;
        translate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(fromY, targetY, duration)
            {
                EasingFunction = easing
            }
        );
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

        if (isActive)
        {
            lyric.Effect = CreateActiveGlowEffect();
        }
        else
        {
            lyric.Effect = distance is >= 1 and <= 3
                ? CreateDepthBlur(distance * 1.0)
                : null;
        }
    }

    private static void ResetLyricLineState(TextBlock lyric, bool isActive, int distance = 1)
    {
        double targetScale = isActive ? 1.02 : 0.96;
        double targetOpacity = GetDepthOpacity(isActive ? 0 : distance);

        lyric.BeginAnimation(UIElement.OpacityProperty, null);
        lyric.Opacity = targetOpacity;
        lyric.Effect = isActive
            ? CreateActiveGlowEffect()
            : distance is >= 1 and <= 3
                ? CreateDepthBlur(distance * 1.0)
                : null;

        if (lyric.RenderTransform is TransformGroup transform &&
            transform.Children[0] is ScaleTransform scale &&
            transform.Children[1] is TranslateTransform translate)
        {
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.Y = isActive ? -2.5 : 0;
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
        UpdateLyricInsets();
        CenterActiveLyric();
    }

    private void UpdateLyricInsets()
    {
        if (_lyricTextBlocks.Count == 0)
            return;
        double viewport = LyricsScrollViewer.ViewportHeight > 0 ? LyricsScrollViewer.ViewportHeight : LyricsScrollViewer.ActualHeight;
        double inset = Math.Max(24, viewport * 0.40);
        LyricsPanel.Margin = new Thickness(24, inset, 24, inset);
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
                    LyricsScrollViewer.ViewportHeight * 0.42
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
        double factor = 1 - Math.Exp(-deltaSeconds * 5.5);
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
        if (LyricsPanel.Children.Count == 1 && LyricsPanel.Children[0] is Border existing && Equals(existing.Tag, message))
            return;

        LyricsPanel.Children.Clear();
        ClearBackingVocals();
        _lyricTextBlocks.Clear();
        _lyricRomanTextBlocks.Clear();
        _lyricTranslationTextBlocks.Clear();
        _lyricRomanCharacterRuns.Clear();
        _lineBackingPanels.Clear();
        _lyricCharacterRuns.Clear();
        _lyricWordContainers.Clear();
        _activeLyricIndex = -1;
        _activeWordLineIndex = -1;
        _activeWordIndex = -1;
        LyricsPanel.Margin = new Thickness(0);

        string heading = message switch
        {
            _ when message.StartsWith("Play a song", StringComparison.Ordinal) || message.StartsWith("Waiting for Spotify", StringComparison.Ordinal) => "Your listening room is ready",
            _ when message.StartsWith("Spotify is playing", StringComparison.Ordinal) => "Detecting track",
            _ when message.StartsWith("Please wait", StringComparison.Ordinal) => "Finding lyrics",
            _ when message.Contains("instrumental", StringComparison.OrdinalIgnoreCase) => "Instrumental track",
            _ => "Lyrics unavailable"
        };
        var shimmerStart = new GradientStop(Color.FromRgb(85, 97, 115), 0.0);
        var shimmerGlow1 = new GradientStop(Color.FromRgb(101, 242, 202), 0.38);
        var shimmerPeak  = new GradientStop(Colors.White, 0.50);
        var shimmerGlow2 = new GradientStop(Color.FromRgb(92, 225, 230), 0.62);
        var shimmerEnd   = new GradientStop(Color.FromRgb(85, 97, 115), 1.0);

        var shimmerBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops = new GradientStopCollection
            {
                shimmerStart, shimmerGlow1, shimmerPeak, shimmerGlow2, shimmerEnd
            }
        };
        var shimmerTransform = new TranslateTransform(-1.0, 0);
        shimmerBrush.RelativeTransform = shimmerTransform;

        var haloEffect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Color.FromRgb(92, 225, 230),
            BlurRadius = 26,
            ShadowDepth = 0,
            Opacity = 0.55
        };

        TextBlock headingText = new()
        {
            Text = heading,
            FontSize = 30,
            FontWeight = FontWeights.Bold,
            Foreground = shimmerBrush,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
            Effect = haloEffect
        };

        if (_animationsEnabled)
        {
            shimmerTransform.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(-1.2, 1.2, TimeSpan.FromMilliseconds(1850))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }
            );
            haloEffect.BeginAnimation(
                System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,
                new DoubleAnimation(0.28, 0.85, TimeSpan.FromMilliseconds(1100))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }
            );
            haloEffect.BeginAnimation(
                System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty,
                new DoubleAnimation(14, 34, TimeSpan.FromMilliseconds(1100))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }
            );
        }

        StackPanel content = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(headingText);
        content.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13.5,
            MaxWidth = 340,
            Foreground = GetThemeBrush("MutedForegroundBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Opacity = 0.78
        });
        Border state = new() { Child = content, Tag = message };
        state.SetBinding(FrameworkElement.MinHeightProperty, new System.Windows.Data.Binding("ActualHeight") { Source = LyricsScrollViewer });
        LyricsPanel.Children.Add(state);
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
