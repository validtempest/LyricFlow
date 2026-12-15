namespace LyricFlow.Models;

public class TrackInfo
{
    public string Title { get; set; } = "No song playing";

    public string Artist { get; set; } = "Waiting for Spotify...";

    public string Album { get; set; } = "";

    public byte[]? ArtworkData { get; set; }

    public string SourceApp { get; set; } = "";

    public string PlaybackStatus { get; set; } = "Disconnected";

    public TimeSpan Position { get; set; } = TimeSpan.Zero;

    public TimeSpan Duration { get; set; } = TimeSpan.Zero;

    public bool IsConnected { get; set; }

    public bool IsPlaying { get; set; }
}
