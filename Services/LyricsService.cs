using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using LyricFlow.Models;

namespace LyricFlow.Services;

public class LyricsService
{
    private const double LrcRedDurationToleranceSeconds = 15;

    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("https://lrclib.net"),
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly HttpClient LyricsPlusHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly string[] LyricsPlusMirrors =
    {
        "https://lyricsplus.prjktla.my.id",
        "https://lyricsplus.binimum.org"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public LyricsService()
    {
        if (Http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            Http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "LyricFlow/1.0"
            );
        }

        if (LyricsPlusHttp.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            LyricsPlusHttp.DefaultRequestHeaders.UserAgent.ParseAdd(
                "LyricFlow/1.0"
            );
        }
    }

    public async Task<LyricsInfo?> GetLyricsAsync(TrackInfo track)
    {
        if (string.IsNullOrWhiteSpace(track.Title) ||
            string.IsNullOrWhiteSpace(track.Artist))
        {
            return null;
        }

        Task<LyricsInfo?> lyricsPlusTask =
            GetLyricsPlusAsync(track);
        Task<LyricsInfo?> betterLyricsTask =
            GetBetterLyricsAsync(track);
        Task<LyricsInfo?> lrcRedTask =
            GetLrcRedAsync(track);
        Task<LyricsInfo?> lrclibTask =
            GetLrclibLyricsAsync(track);

        await Task.WhenAll(
            lyricsPlusTask,
            betterLyricsTask,
            lrcRedTask,
            lrclibTask);

        LyricsInfo? lyricsPlus = await lyricsPlusTask;
        LyricsInfo? betterLyrics = await betterLyricsTask;
        LyricsInfo? lrcRed = await lrcRedTask;
        LyricsInfo? lrclib = await lrclibTask;

        LyricsInfo? bestWordTimedResult = new[] { betterLyrics, lyricsPlus, lrcRed }
            .Where(result => result?.WordSyncCoverage > 0)
            .OrderByDescending(result => result!.WordSyncCoverage)
            .FirstOrDefault();
        if (bestWordTimedResult != null)
            return bestWordTimedResult;

        if (lrclib?.IsSynced == true)
            return lrclib;

        if (betterLyrics?.IsSynced == true)
            return betterLyrics;

        if (lrcRed?.IsSynced == true)
            return lrcRed;

        if (lyricsPlus?.IsSynced == true)
            return lyricsPlus;

        if (HasLyrics(lrclib))
            return lrclib;

        return await GetLyricsOvhAsync(track);
    }

    private static async Task<LyricsInfo?> GetBetterLyricsAsync(
        TrackInfo track)
    {
        string url =
            "https://lyrics-api.boidu.dev/getLyrics" +
            $"?s={Uri.EscapeDataString(track.Title)}" +
            $"&a={Uri.EscapeDataString(track.Artist)}";

        try
        {
            using HttpResponseMessage response =
                await LyricsPlusHttp.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                return null;

            string body = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(body))
                return null;

            string? ttml = null;
            string trimmed = body.TrimStart();
            if (trimmed.StartsWith("<", StringComparison.Ordinal))
            {
                ttml = body;
            }
            else
            {
                BetterLyricsResponse? payload =
                    JsonSerializer.Deserialize<BetterLyricsResponse>(
                        body,
                        JsonOptions
                    );
                ttml = !string.IsNullOrWhiteSpace(payload?.Ttml)
                    ? payload.Ttml
                    : payload?.Lyrics;
            }

            if (string.IsNullOrWhiteSpace(ttml))
                return null;

            List<LyricLine> lines = ParseTtml(ttml);
            if (lines.Count == 0)
                return null;

            return new LyricsInfo
            {
                TrackName = track.Title,
                ArtistName = track.Artist,
                ProviderName = "Better Lyrics",
                TimedLines = lines
            };
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is TaskCanceledException ||
            ex is JsonException ||
            ex is XmlException)
        {
            return null;
        }
    }

    private static async Task<LyricsInfo?> GetLrcRedAsync(
        TrackInfo track)
    {
        string searchUrl =
            "https://lrc.red/search.json?q=" +
            Uri.EscapeDataString($"{track.Title} {track.Artist}");

        try
        {
            using HttpResponseMessage searchResponse =
                await Http.GetAsync(searchUrl);
            if (!searchResponse.IsSuccessStatusCode)
                return null;

            string searchJson =
                await searchResponse.Content.ReadAsStringAsync();
            LrcRedSearchResponse? search =
                JsonSerializer.Deserialize<LrcRedSearchResponse>(
                    searchJson,
                    JsonOptions
                );

            LrcRedHit? hit = search?.Hits
                ?.Where(candidate => IsLrcRedMatch(candidate, track))
                .OrderBy(candidate => DurationDifference(candidate, track))
                .FirstOrDefault();

            if (hit?.Isrc == null)
                return null;

            using HttpResponseMessage lyricsResponse =
                await Http.GetAsync(
                    $"https://lrc.red/s/{hit.Isrc}.ttml"
                );
            if (!lyricsResponse.IsSuccessStatusCode)
                return null;

            string ttml =
                await lyricsResponse.Content.ReadAsStringAsync();
            List<LyricLine> lines = ParseTtml(ttml);

            if (lines.Count == 0)
                return null;

            return new LyricsInfo
            {
                TrackName = track.Title,
                ArtistName = track.Artist,
                ProviderName = "lrc.red",
                TimedLines = lines
            };
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is TaskCanceledException ||
            ex is JsonException ||
            ex is XmlException)
        {
            return null;
        }
    }

    private static List<LyricLine> ParseTtml(string content)
    {
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };

        using StringReader stringReader = new(content);
        using XmlReader xmlReader = XmlReader.Create(stringReader, settings);
        XDocument document = XDocument.Load(xmlReader);
        List<LyricLine> lines = new();

        foreach (XElement paragraph in document
                     .Descendants()
                     .Where(element => element.Name.LocalName == "p"))
        {
            TimeSpan? lineTimestamp =
                ParseTtmlTime(paragraph.Attribute("begin")?.Value);

            List<LyricWord> words = new();
            CollectTtmlWords(paragraph, words);
            if (words.Count > 0)
                words[^1].Text = words[^1].Text.TrimEnd();

            string text = CollectTtmlText(paragraph).Trim();
            if (string.IsNullOrWhiteSpace(text) && words.Count > 0)
                text = string.Concat(words.Select(word => word.Text)).Trim();

            if (string.IsNullOrWhiteSpace(text))
                continue;

            lines.Add(new LyricLine
            {
                Timestamp = lineTimestamp ??
                    (words.Count > 0 ? words[0].Timestamp : TimeSpan.Zero),
                Text = text,
                Words = words
            });
        }

        return lines
            .OrderBy(line => line.Timestamp)
            .ToList();
    }

    private static string CollectTtmlText(XElement element)
    {
        System.Text.StringBuilder text = new();
        foreach (XNode node in element.Nodes())
        {
            if (node is XText textNode)
            {
                text.Append(textNode.Value);
                continue;
            }

            if (node is not XElement child)
                continue;

            string? role = child.Attributes()
                .FirstOrDefault(attribute =>
                    attribute.Name.LocalName == "role")
                ?.Value;
            if (role is "x-bg" or "x-translation" or "x-roman")
                continue;

            text.Append(CollectTtmlText(child));
        }

        return text.ToString();
    }

    private static List<LyricWord> MergeTimedSegments(
        IEnumerable<LyricWord> segments)
    {
        List<LyricWord> words = new();
        System.Text.StringBuilder text = new();
        TimeSpan timestamp = TimeSpan.Zero;
        TimeSpan endTimestamp = TimeSpan.Zero;

        void AddWord()
        {
            if (text.Length == 0)
                return;

            words.Add(new LyricWord
            {
                Timestamp = timestamp,
                Duration = endTimestamp > timestamp
                    ? endTimestamp - timestamp
                    : TimeSpan.Zero,
                Text = text.ToString()
            });
            text.Clear();
            endTimestamp = TimeSpan.Zero;
        }

        foreach (LyricWord segment in segments.OrderBy(item => item.Timestamp))
        {
            if (text.Length > 0 &&
                !string.IsNullOrWhiteSpace(segment.Text) &&
                char.IsWhiteSpace(segment.Text[0]))
            {
                AddWord();
            }

            if (text.Length == 0)
            {
                timestamp = segment.Timestamp;
                endTimestamp = timestamp;
            }

            text.Append(segment.Text);
            TimeSpan segmentEnd = segment.Timestamp + segment.Duration;
            if (segmentEnd > endTimestamp)
                endTimestamp = segmentEnd;

            if (segment.Text.Length > 0 &&
                char.IsWhiteSpace(segment.Text[^1]))
            {
                AddWord();
            }
        }

        AddWord();
        return words;
    }

    private static void CollectTtmlWords(
        XElement element,
        List<LyricWord> words)
    {
        foreach (XNode node in element.Nodes())
        {
            if (node is XElement child)
            {
                string? role = child.Attributes()
                    .FirstOrDefault(attribute =>
                        attribute.Name.LocalName == "role")
                    ?.Value;
                if (role is "x-bg" or "x-translation" or "x-roman")
                    continue;

                TimeSpan? timestamp =
                    ParseTtmlTime(child.Attribute("begin")?.Value);
                bool hasTimedChildren = child
                    .Descendants()
                    .Any(descendant =>
                        descendant.Attribute("begin") != null);

                if (child.Name.LocalName == "span" &&
                    timestamp.HasValue &&
                    !hasTimedChildren)
                {
                    if (!string.IsNullOrEmpty(child.Value))
                    {
                        TimeSpan? endTimestamp =
                            ParseTtmlTime(child.Attribute("end")?.Value);

                        words.Add(new LyricWord
                        {
                            Timestamp = timestamp.Value,
                            Duration = endTimestamp > timestamp
                                ? endTimestamp.Value - timestamp.Value
                                : TimeSpan.Zero,
                            Text = child.Value
                        });
                    }
                }
                else
                {
                    CollectTtmlWords(child, words);
                }
            }
            else if (node is XText text &&
                     words.Count > 0 &&
                     !string.IsNullOrEmpty(text.Value))
            {
                string value = string.IsNullOrWhiteSpace(text.Value)
                    ? " "
                    : Regex.Replace(text.Value, @"\s+", " ");
                words[^1].Text += value;
            }
        }
    }

    private static TimeSpan? ParseTtmlTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (double.TryParse(
                value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double seconds) &&
            double.IsFinite(seconds) &&
            seconds >= 0 &&
            seconds <= 86400)
        {
            return TimeSpan.FromSeconds(seconds);
        }

        string[] parts = value.Split(':');
        if (parts.Length is < 2 or > 3 ||
            !double.TryParse(
                parts[^1],
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double finalSeconds))
        {
            return null;
        }

        if (parts.Length == 2 &&
            int.TryParse(parts[0], out int minutes))
        {
            return ToTtmlTime(minutes * 60 + finalSeconds);
        }

        if (parts.Length == 3 &&
            int.TryParse(parts[0], out int hours) &&
            int.TryParse(parts[1], out int remainingMinutes))
        {
            return ToTtmlTime(
                hours * 3600 + remainingMinutes * 60 + finalSeconds
            );
        }

        return null;
    }

    private static TimeSpan? ToTtmlTime(double seconds)
    {
        return double.IsFinite(seconds) &&
            seconds >= 0 &&
            seconds <= 86400
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }

    private static bool IsLrcRedMatch(
        LrcRedHit candidate,
        TrackInfo track)
    {
        if (candidate.Isrc == null ||
            !Regex.IsMatch(
                candidate.Isrc,
                @"^[A-Z]{2}[A-Z0-9]{3}\d{7}$",
                RegexOptions.IgnoreCase))
        {
            return false;
        }

        if (NormalizeCoreTitle(candidate.Title ?? "") !=
            NormalizeCoreTitle(track.Title))
        {
            return false;
        }

        string candidateArtist = Normalize(candidate.Artist ?? "");
        string requestedArtist = Normalize(track.Artist);
        if (string.IsNullOrEmpty(candidateArtist) ||
            string.IsNullOrEmpty(requestedArtist) ||
            (!candidateArtist.Contains(requestedArtist) &&
             !requestedArtist.Contains(candidateArtist)))
        {
            return false;
        }

        if (!VersionMarkers(candidate.Title ?? "")
            .SetEquals(VersionMarkers(track.Title)))
        {
            return false;
        }

        return DurationDifference(candidate, track) <=
            LrcRedDurationToleranceSeconds;
    }

    private static string NormalizeCoreTitle(string title)
    {
        string withoutBrackets =
            Regex.Replace(title, @"\([^)]*\)|\[[^]]*\]", " ");
        string core = withoutBrackets.Split(" - ")[0];
        return Normalize(core);
    }

    private static HashSet<string> VersionMarkers(string title)
    {
        string[] markers =
        {
            "live", "remix", "acoustic", "unplugged", "instrumental",
            "karaoke", "demo", "edit", "cover", "slowed", "sped",
            "reverb", "nightcore", "extended"
        };

        string[] words = Normalize(title).Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries
        );

        return markers
            .Where(marker => words.Contains(marker))
            .ToHashSet();
    }

    private static double DurationDifference(
        LrcRedHit candidate,
        TrackInfo track)
    {
        if (candidate.Duration is null ||
            track.Duration <= TimeSpan.Zero)
        {
            return 0;
        }

        return Math.Abs(
            candidate.Duration.Value - track.Duration.TotalSeconds
        );
    }

    private sealed class LrcRedSearchResponse
    {
        public List<LrcRedHit>? Hits { get; set; }
    }

    private sealed class LrcRedHit
    {
        public string? Isrc { get; set; }
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public double? Duration { get; set; }
    }

    private static async Task<LyricsInfo?> GetLrclibLyricsAsync(
        TrackInfo track)
    {
        LyricsInfo? exactResult = null;

        // 1. Coba pencarian berdasarkan metadata lengkap.
        if (track.Duration.TotalSeconds > 0)
        {
            string exactUrl =
                "/api/get" +
                $"?track_name={Uri.EscapeDataString(track.Title)}" +
                $"&artist_name={Uri.EscapeDataString(track.Artist)}" +
                $"&album_name={Uri.EscapeDataString(track.Album ?? "")}" +
                $"&duration={(int)Math.Round(track.Duration.TotalSeconds)}";

            exactResult = await RequestOneAsync(exactUrl);

            // Jika sudah memiliki synced lyrics, langsung gunakan.
            if (exactResult != null &&
                exactResult.IsSynced)
            {
                return SetProvider(exactResult, "LRCLIB");
            }
        }

        // 2. Cari alternatif berdasarkan judul dan artis.
        string searchUrl =
            "/api/search" +
            $"?track_name={Uri.EscapeDataString(track.Title)}" +
            $"&artist_name={Uri.EscapeDataString(track.Artist)}";

        List<LyricsInfo>? results =
            await RequestManyAsync(searchUrl);

        if (results == null || results.Count == 0)
        {
            return SetProvider(exactResult, "LRCLIB");
        }

        // 3. Prioritaskan hasil yang memiliki timestamp LRC.
        LyricsInfo? bestResult = results
            .Where(HasLyrics)
            .OrderByDescending(x => x.IsSynced)
            .ThenByDescending(x => ScoreMatch(x, track))
            .FirstOrDefault();

        // 4. Jika hasil pencarian tidak ditemukan,
        // gunakan hasil exact sebelumnya jika tersedia.
        if (bestResult != null)
        {
            return SetProvider(bestResult, "LRCLIB");
        }

        return SetProvider(exactResult, "LRCLIB");
    }

    private static async Task<LyricsInfo?> GetLyricsPlusAsync(
        TrackInfo track)
    {
        using CancellationTokenSource cancellation = new(
            TimeSpan.FromSeconds(8)
        );

        List<Task<LyricsInfo?>> pending = LyricsPlusMirrors
            .Select(host => RequestLyricsPlusAsync(host, track, cancellation.Token))
            .ToList();

        LyricsInfo? bestResult = null;

        while (pending.Count > 0)
        {
            Task<LyricsInfo?> completed = await Task.WhenAny(pending);
            pending.Remove(completed);

            LyricsInfo? result = await completed;
            if (result?.HasWordSync == true)
            {
                cancellation.Cancel();
                await Task.WhenAll(pending);
                return result;
            }

            if (result?.IsSynced == true &&
                (bestResult == null ||
                 result.WordSyncCoverage > bestResult.WordSyncCoverage))
            {
                bestResult = result;
            }
        }

        return bestResult;
    }

    private static async Task<LyricsInfo?> RequestLyricsPlusAsync(
        string host,
        TrackInfo track,
        CancellationToken cancellationToken)
    {
        string url =
            $"{host}/v2/lyrics/get" +
            $"?title={Uri.EscapeDataString(track.Title)}" +
            $"&artist={Uri.EscapeDataString(track.Artist)}" +
            $"&duration={(int)Math.Round(track.Duration.TotalSeconds)}" +
            $"&album={Uri.EscapeDataString(track.Album ?? "")}";

        try
        {
            using HttpResponseMessage response =
                await LyricsPlusHttp.GetAsync(url, cancellationToken);

            if (!response.IsSuccessStatusCode)
                return null;

            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            LyricsPlusResponse? payload =
                JsonSerializer.Deserialize<LyricsPlusResponse>(
                    json,
                    JsonOptions
                );

            List<LyricLine> lines = ParseLyricsPlus(payload);
            if (lines.Count == 0)
                return null;

            return new LyricsInfo
            {
                TrackName = track.Title,
                ArtistName = track.Artist,
                ProviderName = "LyricsPlus",
                TimedLines = lines
            };
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is OperationCanceledException ||
            ex is JsonException)
        {
            return null;
        }
    }

    private static List<LyricLine> ParseLyricsPlus(
        LyricsPlusResponse? response)
    {
        List<LyricLine> lines = new();

        foreach (LyricsPlusLine source in response?.Lyrics ?? new())
        {
            List<LyricWord> syllables = (source.Syllabus ?? new())
                .Where(word =>
                    word.Time.HasValue &&
                    word.Time.Value >= 0 &&
                    word.Time.Value <= 86400000 &&
                    !string.IsNullOrEmpty(word.Text))
                .Select(word => new LyricWord
                {
                    Timestamp = TimeSpan.FromMilliseconds(word.Time!.Value),
                    Duration = TimeSpan.FromMilliseconds(
                        Math.Max(word.Duration ?? 0, 0)
                    ),
                    Text = word.Text!
                })
                .ToList();
            List<LyricWord> words = MergeTimedSegments(syllables);

            if (source.Time is < 0 or > 86400000)
                continue;

            string text = string.IsNullOrWhiteSpace(source.Text)
                ? string.Concat(words.Select(word => word.Text)).Trim()
                : source.Text.Trim();

            if (string.IsNullOrWhiteSpace(text))
                continue;

            TimeSpan timestamp = source.Time.HasValue
                ? TimeSpan.FromMilliseconds(source.Time.Value)
                : words.Count > 0 ? words[0].Timestamp : TimeSpan.Zero;

            lines.Add(new LyricLine
            {
                Timestamp = timestamp,
                Text = text,
                Words = words
            });
        }

        return lines
            .OrderBy(line => line.Timestamp)
            .ToList();
    }

    private static async Task<LyricsInfo?> GetLyricsOvhAsync(
        TrackInfo track)
    {
        string url =
            "https://api.lyrics.ovh/v1/" +
            $"{Uri.EscapeDataString(track.Artist)}/" +
            Uri.EscapeDataString(track.Title);

        try
        {
            using HttpResponseMessage response = await Http.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                return null;

            string json = await response.Content.ReadAsStringAsync();
            LyricsOvhResponse? result =
                JsonSerializer.Deserialize<LyricsOvhResponse>(
                    json,
                    JsonOptions
                );

            if (string.IsNullOrWhiteSpace(result?.Lyrics))
                return null;

            return new LyricsInfo
            {
                TrackName = track.Title,
                ArtistName = track.Artist,
                ProviderName = "lyrics.ovh",
                PlainLyrics = result.Lyrics
            };
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is TaskCanceledException ||
            ex is JsonException)
        {
            return null;
        }
    }

    private static LyricsInfo? SetProvider(
        LyricsInfo? lyrics,
        string providerName)
    {
        if (lyrics != null)
            lyrics.ProviderName = providerName;

        return lyrics;
    }

    private static int ScoreMatch(
        LyricsInfo item,
        TrackInfo track)
    {
        int score = 0;

        if (Normalize(item.TrackName) ==
            Normalize(track.Title))
        {
            score += 3;
        }

        if (Normalize(item.ArtistName)
            .Contains(Normalize(track.Artist)))
        {
            score += 2;
        }

        return score;
    }

    private static string Normalize(string value)
    {
        return value.Trim().ToLowerInvariant();
    }

    private static bool HasLyrics(LyricsInfo? item)
    {
        return item != null &&
            (item.IsInstrumental ||
             item.IsSynced ||
             !string.IsNullOrWhiteSpace(item.PlainLyrics));
    }

    private static async Task<LyricsInfo?> RequestOneAsync(
        string url)
    {
        try
        {
            using HttpResponseMessage response =
                await Http.GetAsync(url);

            if (!response.IsSuccessStatusCode)
                return null;

            string json =
                await response.Content.ReadAsStringAsync();

            return JsonSerializer.Deserialize<LyricsInfo>(
                json,
                JsonOptions);
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is TaskCanceledException ||
            ex is JsonException)
        {
            return null;
        }
    }

    private static async Task<List<LyricsInfo>?> RequestManyAsync(
        string url)
    {
        try
        {
            using HttpResponseMessage response =
                await Http.GetAsync(url);

            if (!response.IsSuccessStatusCode)
                return null;

            string json =
                await response.Content.ReadAsStringAsync();

            return JsonSerializer.Deserialize<List<LyricsInfo>>(
                json,
                JsonOptions);
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is TaskCanceledException ||
            ex is JsonException)
        {
            return null;
        }
    }

    private sealed class LyricsPlusResponse
    {
        public List<LyricsPlusLine>? Lyrics { get; set; }
    }

    private sealed class LyricsPlusLine
    {
        public long? Time { get; set; }
        public string? Text { get; set; }

        [JsonPropertyName("syllabus")]
        public List<LyricsPlusWord>? Syllabus { get; set; }
    }

    private sealed class LyricsPlusWord
    {
        public long? Time { get; set; }
        public long? Duration { get; set; }
        public string? Text { get; set; }
    }

    private sealed class BetterLyricsResponse
    {
        public string? Ttml { get; set; }
        public string? Lyrics { get; set; }
    }

    private sealed class LyricsOvhResponse
    {
        public string? Lyrics { get; set; }
    }
}
