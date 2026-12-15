using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LyricFlow.Models;

public class LyricsInfo
{
    public string TrackName { get; set; } = "";
    public string ArtistName { get; set; } = "";
    public string ProviderName { get; set; } = "";

    public string PlainLyrics { get; set; } = "";
    public string SyncedLyrics { get; set; } = "";
    public List<LyricLine> TimedLines { get; set; } = new();

    public bool IsSynced =>
        TimedLines.Count > 0 ||
        !string.IsNullOrWhiteSpace(SyncedLyrics);

    public bool HasWordSync =>
        WordSyncCoverage >= 1;

    public double WordSyncCoverage
    {
        get
        {
            LyricLine[] lines = TimedLines
                .Where(line => !string.IsNullOrWhiteSpace(line.Text))
                .ToArray();
            return lines.Length == 0
                ? 0
                : (double)lines.Count(HasCompleteWordTiming) / lines.Length;
        }
    }

    public static bool HasCompleteWordTiming(LyricLine line)
    {
        int expectedWords = Regex.Matches(line.Text, @"\S+").Count;
        if (expectedWords == 0)
            return true;

        if (line.Words.Count < expectedWords)
            return false;

        string text = Regex.Replace(line.Text, @"\s+", "");
        string timedText = Regex.Replace(
            string.Concat(line.Words.Select(word => word.Text)),
            @"\s+",
            "");
        if (!string.Equals(text, timedText, System.StringComparison.Ordinal))
            return false;

        return line.Words
            .Select(word => word.Timestamp)
            .Distinct()
            .Count() >= expectedWords;
    }

    public bool IsInstrumental { get; set; }
}
