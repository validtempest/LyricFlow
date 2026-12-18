namespace LyricFlow.Models;

public class LyricLine
{
    public TimeSpan Timestamp { get; set; }

    public TimeSpan EndTimestamp { get; set; } = TimeSpan.Zero;

    public string Text { get; set; } = "";

    public bool IsBackingVocal { get; set; }

    public List<LyricWord> Words { get; set; } = new();
}
