namespace LyricFlow.Models;

public class LyricLine
{
    public TimeSpan Timestamp { get; set; }

    public TimeSpan EndTimestamp { get; set; } = TimeSpan.Zero;

    public string Text { get; set; } = "";

    public string RomanizedText { get; set; } = "";

    public string TranslatedText { get; set; } = "";

    public bool IsBackingVocal { get; set; }

    public string Agent { get; set; } = "";

    public List<LyricWord> Words { get; set; } = new();
}
