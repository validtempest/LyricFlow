namespace LyricFlow.Models;

public class LyricLine
{
    public TimeSpan Timestamp { get; set; }

    public string Text { get; set; } = "";

    public List<LyricWord> Words { get; set; } = new();
}
