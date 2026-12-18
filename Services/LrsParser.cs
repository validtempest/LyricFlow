using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LyricFlow.Models;

namespace LyricFlow.Services;

public class LrcParser
{
    private static readonly Regex TimestampRegex = new(
        @"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]",
        RegexOptions.Compiled
    );

    private static readonly Regex WordTimestampRegex = new(
        @"<(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?>",
        RegexOptions.Compiled
    );

    private static readonly Regex BackingTagRegex = new(
        @"^\[(?:bg|backing)\s*:\s*(.+)\]$|^(?:v2|bg)\s*:\s*(.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase
    );

    public List<LyricLine> Parse(string lrcText)
    {
        List<LyricLine> lyrics = new();

        if (string.IsNullOrWhiteSpace(lrcText))
            return lyrics;

        string[] lines = lrcText.Split(
            new[] { "\r\n", "\n", "\r" },
            StringSplitOptions.None
        );

        foreach (string line in lines)
        {
            MatchCollection matches =
                TimestampRegex.Matches(line);

            if (matches.Count == 0)
                continue;

            string rawLyricText =
                TimestampRegex.Replace(line, "").Trim();

            if (string.IsNullOrWhiteSpace(rawLyricText))
                continue;

            bool isExplicitBacking = false;
            Match backingMatch = BackingTagRegex.Match(rawLyricText);
            if (backingMatch.Success)
            {
                isExplicitBacking = true;
                rawLyricText = (backingMatch.Groups[1].Success
                    ? backingMatch.Groups[1].Value
                    : backingMatch.Groups[2].Value).Trim();
            }

            foreach (Match match in matches)
            {
                TimeSpan timestamp = ParseTimestamp(match);
                List<LyricWord> words =
                    ParseWordTimestamps(rawLyricText, timestamp);

                string text = words.Count == 0
                    ? rawLyricText
                    : string.Concat(words.Select(word => word.Text)).Trim();

                if (string.IsNullOrWhiteSpace(text))
                    continue;

                bool isSameTimestampParenthesized =
                    !isExplicitBacking &&
                    text.StartsWith('(') &&
                    text.EndsWith(')') &&
                    lyrics.Any(existing =>
                        !existing.IsBackingVocal &&
                        existing.Timestamp == timestamp);

                TimeSpan endTimestamp = TimeSpan.Zero;
                if (words.Count > 0)
                {
                    LyricWord lastWord = words[^1];
                    if (lastWord.Duration > TimeSpan.Zero)
                        endTimestamp = lastWord.Timestamp + lastWord.Duration;
                }

                lyrics.Add(new LyricLine
                {
                    Timestamp = timestamp,
                    EndTimestamp = endTimestamp,
                    Text = text,
                    IsBackingVocal = isExplicitBacking || isSameTimestampParenthesized,
                    Words = words
                });
            }
        }

        List<LyricLine> ordered = lyrics
            .OrderBy(x => x.Timestamp)
            .ThenBy(x => x.IsBackingVocal)
            .ToList();

        for (int i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].IsBackingVocal &&
                ordered[i].EndTimestamp <= ordered[i].Timestamp)
            {
                TimeSpan? nextMain = ordered
                    .Skip(i + 1)
                    .FirstOrDefault(x => !x.IsBackingVocal && x.Timestamp > ordered[i].Timestamp)
                    ?.Timestamp;

                TimeSpan duration = nextMain.HasValue
                    ? TimeSpan.FromSeconds(Math.Clamp((nextMain.Value - ordered[i].Timestamp).TotalSeconds, 1.5, 5.0))
                    : TimeSpan.FromSeconds(3.0);

                ordered[i].EndTimestamp = ordered[i].Timestamp + duration;
            }
        }

        return ordered;
    }

    private static List<LyricWord> ParseWordTimestamps(
        string text,
        TimeSpan lineTimestamp)
    {
        MatchCollection matches = WordTimestampRegex.Matches(text);
        List<LyricWord> words = new();

        if (matches.Count == 0)
            return words;

        if (matches[0].Index > 0)
        {
            string prefix = text[..matches[0].Index];
            if (!string.IsNullOrEmpty(prefix))
            {
                words.Add(new LyricWord
                {
                    Timestamp = lineTimestamp,
                    Text = prefix
                });
            }
        }

        for (int i = 0; i < matches.Count; i++)
        {
            Match match = matches[i];
            TimeSpan wordTimestamp = ParseTimestamp(match);
            int textStart = match.Index + match.Length;
            int textEnd = i + 1 < matches.Count
                ? matches[i + 1].Index
                : text.Length;
            string wordText = text[textStart..textEnd];

            if (!string.IsNullOrEmpty(wordText))
            {
                TimeSpan duration = TimeSpan.Zero;
                if (i + 1 < matches.Count)
                {
                    TimeSpan nextTimestamp = ParseTimestamp(matches[i + 1]);
                    if (nextTimestamp > wordTimestamp)
                        duration = nextTimestamp - wordTimestamp;
                }

                words.Add(new LyricWord
                {
                    Timestamp = wordTimestamp,
                    Duration = duration,
                    Text = wordText
                });
            }
        }

        return words;
    }

    private static TimeSpan ParseTimestamp(Match match)
    {
        int minutes = int.Parse(match.Groups[1].Value);
        int seconds = int.Parse(match.Groups[2].Value);
        string fraction = match.Groups[3].Value;
        int milliseconds = string.IsNullOrEmpty(fraction)
            ? 0
            : int.Parse(fraction.PadRight(3, '0'));

        return new TimeSpan(
            0,
            0,
            minutes,
            seconds,
            milliseconds
        );
    }
}
