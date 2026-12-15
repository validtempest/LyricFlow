namespace LyricFlow.Models;

public class LyricWord
{
    public TimeSpan Timestamp { get; set; }

    public TimeSpan Duration { get; set; }

    public string Text { get; set; } = "";
}
