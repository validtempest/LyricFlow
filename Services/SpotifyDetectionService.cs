using System;
using System.Linq;
using Windows.Storage.Streams;
using Windows.Media.Control;
using LyricFlow.Models;

namespace LyricFlow.Services;

public class SpotifyDetectionService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private string _cachedArtworkTrackKey = "";
    private byte[]? _cachedArtwork;

    public async Task InitializeAsync()
    {
        _manager =
            await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
    }

    public async Task<TrackInfo> GetCurrentTrackAsync()
    {
        if (_manager == null)
        {
            await InitializeAsync();
        }

        var spotifySessions = _manager!.GetSessions()
            .Where(session => session.SourceAppUserModelId.Contains(
                "Spotify",
                StringComparison.OrdinalIgnoreCase
            ))
            .ToArray();

        if (spotifySessions.Length == 0)
        {
            return new TrackInfo
            {
                IsConnected = false,
                PlaybackStatus = "Waiting for Spotify"
            };
        }

        var candidates = await Task.WhenAll(spotifySessions.Select(
            async session => new
            {
                Session = session,
                Properties = await session.TryGetMediaPropertiesAsync(),
                PlaybackInfo = session.GetPlaybackInfo(),
                Timeline = session.GetTimelineProperties()
            }
        ));

        var selected = candidates
            .OrderByDescending(candidate =>
                IsPlaying(candidate.PlaybackInfo) &&
                HasTrackMetadata(candidate.Properties)
            )
            .ThenByDescending(candidate =>
                IsPlaying(candidate.PlaybackInfo)
            )
            .ThenByDescending(candidate =>
                HasTrackMetadata(candidate.Properties)
            )
            .ThenByDescending(candidate =>
                candidate.Timeline.LastUpdatedTime
            )
            .First();

        var spotifySession = selected.Session;
        var properties = selected.Properties;
        var playbackInfo = selected.PlaybackInfo;
        var timeline = selected.Timeline;

        bool isPlaying = IsPlaying(playbackInfo);

        string title = string.IsNullOrWhiteSpace(properties.Title)
            ? ""
            : properties.Title;
        string artist = string.IsNullOrWhiteSpace(properties.Artist)
            ? ""
            : properties.Artist;
        string album = properties.AlbumTitle ?? "";
        string trackKey = $"{title}|{artist}|{album}";

        if (trackKey != _cachedArtworkTrackKey || _cachedArtwork == null)
        {
            _cachedArtworkTrackKey = trackKey;
            _cachedArtwork = await ReadArtworkAsync(properties.Thumbnail);
        }

        TimeSpan position = timeline.Position;
        if (isPlaying &&
            timeline.LastUpdatedTime != DateTimeOffset.MinValue)
        {
            TimeSpan elapsedSinceUpdate =
                DateTimeOffset.UtcNow - timeline.LastUpdatedTime;

            if (elapsedSinceUpdate > TimeSpan.Zero)
                position += elapsedSinceUpdate;
        }

        if (timeline.EndTime > TimeSpan.Zero &&
            position > timeline.EndTime)
        {
            position = timeline.EndTime;
        }

        return new TrackInfo
        {
            Title = title,

            Artist = artist,

            Album = album,

            SourceApp = spotifySession.SourceAppUserModelId,

            PlaybackStatus = isPlaying ? "Playing" : "Paused",

            ArtworkData = _cachedArtwork,

            Position = position,

            Duration = timeline.EndTime,

            IsConnected = true,

            IsPlaying = isPlaying
        };
    }

    private static bool IsPlaying(
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playbackInfo)
    {
        return playbackInfo?.PlaybackStatus ==
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
    }

    private static bool HasTrackMetadata(
        GlobalSystemMediaTransportControlsSessionMediaProperties? properties)
    {
        return properties != null &&
            !string.IsNullOrWhiteSpace(properties.Title) &&
            !string.IsNullOrWhiteSpace(properties.Artist);
    }

    private static async Task<byte[]?> ReadArtworkAsync(
        IRandomAccessStreamReference? thumbnail)
    {
        if (thumbnail == null)
            return null;

        try
        {
            using IRandomAccessStreamWithContentType stream =
                await thumbnail.OpenReadAsync();

            if (stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
                return null;

            uint size = checked((uint)stream.Size);
            using DataReader reader = new(stream.GetInputStreamAt(0));
            await reader.LoadAsync(size);

            byte[] imageData = new byte[checked((int)size)];
            reader.ReadBytes(imageData);
            return imageData;
        }
        catch
        {
            return null;
        }
    }
}
