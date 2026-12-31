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

    private static readonly HttpClient LiriqoHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private static readonly HttpClient NetEaseHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private static readonly HttpClient AmllHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly SemaphoreSlim AmllIndexLock = new(1, 1);
    private static List<AmllIndexEntry>? _amllIndexCache;
    private static DateTime _amllIndexLoadedUtc = DateTime.MinValue;
    private static readonly TimeSpan AmllIndexTtl = TimeSpan.FromHours(6);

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

        if (LiriqoHttp.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            LiriqoHttp.DefaultRequestHeaders.UserAgent.ParseAdd(
                "LyricFlow/1.0"
            );
            LiriqoHttp.DefaultRequestHeaders.Add(
                "X-Client-ID",
                "lyricflow-desktop"
            );
        }

        if (NetEaseHttp.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            NetEaseHttp.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36"
            );
            NetEaseHttp.DefaultRequestHeaders.Referrer = new Uri("https://music.163.com/");
        }

        if (AmllHttp.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            AmllHttp.DefaultRequestHeaders.UserAgent.ParseAdd(
                "LyricFlow/1.0"
            );
        }
    }

    public async Task<LyricsInfo?> GetLyricsAsync(
        TrackInfo track,
        string? preferredProvider = null)
    {
        if (string.IsNullOrWhiteSpace(track.Title) ||
            string.IsNullOrWhiteSpace(track.Artist))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredProvider) &&
            !string.Equals(preferredProvider, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            return preferredProvider switch
            {
                "lrc.red" => await GetLrcRedAsync(track),
                "AMLL TTML DB" => await GetAmllTtmlDbAsync(track),
                "Better Lyrics" => await GetBetterLyricsAsync(track),
                "LiriQo" => await GetLiriqoAsync(track),
                "NetEase YRC" => await GetNetEaseAsync(track),
                "LyricsPlus" => await GetLyricsPlusAsync(track),
                "lyrics.ovh" => await GetLyricsOvhAsync(track),
                "LRCLIB" => await GetLrclibLyricsAsync(track),
                _ => null
            };
        }

        Task<LyricsInfo?> lrcRedTask =
            GetLrcRedAsync(track);
        Task<LyricsInfo?> amllTask =
            GetAmllTtmlDbAsync(track);
        Task<LyricsInfo?> betterLyricsTask =
            GetBetterLyricsAsync(track);
        Task<LyricsInfo?> liriqoTask =
            GetLiriqoAsync(track);
        Task<LyricsInfo?> netEaseTask =
            GetNetEaseAsync(track);
        Task<LyricsInfo?> lyricsPlusTask =
            GetLyricsPlusAsync(track);
        Task<LyricsInfo?> lrclibTask =
            GetLrclibLyricsAsync(track);

        await Task.WhenAll(
            lrcRedTask,
            amllTask,
            betterLyricsTask,
            liriqoTask,
            netEaseTask,
            lyricsPlusTask,
            lrclibTask);

        LyricsInfo? lrcRed = await lrcRedTask;
        LyricsInfo? amll = await amllTask;
        LyricsInfo? betterLyrics = await betterLyricsTask;
        LyricsInfo? liriqo = await liriqoTask;
        LyricsInfo? netEase = await netEaseTask;
        LyricsInfo? lyricsPlus = await lyricsPlusTask;
        LyricsInfo? lrclib = await lrclibTask;

        // Priority: lrc.red -> AMLL TTML DB -> Better Lyrics -> LiriQo -> NetEase YRC -> LyricsPlus -> lyrics.ovh -> LRCLIB
        if (lrcRed?.WordSyncCoverage > 0)
            return lrcRed;

        if (amll?.WordSyncCoverage > 0)
            return amll;

        LyricsInfo? bestWordTimedResult = new[] { betterLyrics, liriqo, netEase, lyricsPlus }
            .Where(result => result?.WordSyncCoverage > 0)
            .OrderByDescending(result => result!.WordSyncCoverage)
            .FirstOrDefault();
        if (bestWordTimedResult != null)
            return bestWordTimedResult;

        if (lrcRed?.IsSynced == true)
            return lrcRed;

        if (amll?.IsSynced == true)
            return amll;

        if (betterLyrics?.IsSynced == true)
            return betterLyrics;

        if (liriqo?.IsSynced == true)
            return liriqo;

        if (netEase?.IsSynced == true)
            return netEase;

        if (lyricsPlus?.IsSynced == true)
            return lyricsPlus;

        LyricsInfo? lyricsOvh = await GetLyricsOvhAsync(track);
        if (HasLyrics(lyricsOvh))
            return lyricsOvh;

        if (lrclib?.IsSynced == true)
            return lrclib;

        if (HasLyrics(liriqo))
            return liriqo;

        return HasLyrics(lrclib) ? lrclib : null;
    }

    private static async Task<LyricsInfo?> GetAmllTtmlDbAsync(
        TrackInfo track)
    {
        try
        {
            List<AmllIndexEntry>? index = await GetAmllIndexAsync();
            if (index == null || index.Count == 0)
                return null;

            string targetTitle = Normalize(track.Title);
            string targetCoreTitle = NormalizeCoreTitle(track.Title);
            string targetArtist = Normalize(track.Artist);
            HashSet<string> targetVersions = VersionMarkers(track.Title);

            AmllIndexEntry? match = index
                .Select(entry => (Entry: entry, Score: ScoreAmllEntry(entry, targetTitle, targetCoreTitle, targetArtist, targetVersions)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Entry)
                .FirstOrDefault();

            if (match == null || string.IsNullOrWhiteSpace(match.RawLyricFile))
                return null;

            string ttmlUrl =
                "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/refs/heads/main/raw-lyrics/" +
                Uri.EscapeDataString(match.RawLyricFile);

            using HttpResponseMessage response = await AmllHttp.GetAsync(ttmlUrl);
            if (!response.IsSuccessStatusCode)
                return null;

            string ttml = await response.Content.ReadAsStringAsync();
            List<LyricLine> lines = ParseTtml(ttml);
            if (lines.Count == 0)
                return null;

            return new LyricsInfo
            {
                TrackName = track.Title,
                ArtistName = track.Artist,
                ProviderName = "AMLL TTML DB",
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

    private static async Task<List<AmllIndexEntry>?> GetAmllIndexAsync()
    {
        if (_amllIndexCache != null &&
            DateTime.UtcNow - _amllIndexLoadedUtc < AmllIndexTtl)
        {
            return _amllIndexCache;
        }

        await AmllIndexLock.WaitAsync();
        try
        {
            if (_amllIndexCache != null &&
                DateTime.UtcNow - _amllIndexLoadedUtc < AmllIndexTtl)
            {
                return _amllIndexCache;
            }

            const string indexUrl =
                "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/refs/heads/main/metadata/raw-lyrics-index.jsonl";

            using HttpResponseMessage response = await AmllHttp.GetAsync(indexUrl);
            if (!response.IsSuccessStatusCode)
                return _amllIndexCache;

            string body = await response.Content.ReadAsStringAsync();
            List<AmllIndexEntry> entries = new();

            using StringReader reader = new(body);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    JsonElement root = doc.RootElement;
                    if (!root.TryGetProperty("rawLyricFile", out JsonElement fileProp))
                        continue;

                    string? file = fileProp.GetString();
                    if (string.IsNullOrWhiteSpace(file))
                        continue;

                    List<string> titles = new();
                    List<string> artists = new();

                    if (root.TryGetProperty("metadata", out JsonElement metaProp) &&
                        metaProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement pair in metaProp.EnumerateArray())
                        {
                            if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() < 2)
                                continue;

                            string? key = pair[0].GetString();
                            JsonElement values = pair[1];
                            if (values.ValueKind != JsonValueKind.Array)
                                continue;

                            if (key == "musicName")
                            {
                                foreach (JsonElement v in values.EnumerateArray())
                                {
                                    string? s = v.GetString();
                                    if (!string.IsNullOrWhiteSpace(s))
                                        titles.Add(s);
                                }
                            }
                            else if (key == "artists")
                            {
                                foreach (JsonElement v in values.EnumerateArray())
                                {
                                    string? s = v.GetString();
                                    if (!string.IsNullOrWhiteSpace(s))
                                        artists.Add(s);
                                }
                            }
                        }
                    }

                    if (titles.Count > 0 && artists.Count > 0)
                    {
                        entries.Add(new AmllIndexEntry(file, titles, artists));
                    }
                }
                catch (JsonException)
                {
                    // Skip malformed index lines
                }
            }

            if (entries.Count > 0)
            {
                _amllIndexCache = entries;
                _amllIndexLoadedUtc = DateTime.UtcNow;
            }

            return _amllIndexCache;
        }
        finally
        {
            AmllIndexLock.Release();
        }
    }

    private static int ScoreAmllEntry(
        AmllIndexEntry entry,
        string targetTitle,
        string targetCoreTitle,
        string targetArtist,
        HashSet<string> targetVersions)
    {
        bool exactTitle = entry.Titles.Any(t => Normalize(t) == targetTitle);
        bool coreTitle = entry.Titles.Any(t =>
            NormalizeCoreTitle(t) == targetCoreTitle &&
            VersionMarkers(t).SetEquals(targetVersions));

        if (!exactTitle && !coreTitle)
            return 0;

        bool artistMatch = entry.Artists.Any(a =>
        {
            string na = Normalize(a);
            return !string.IsNullOrEmpty(na) &&
                   !string.IsNullOrEmpty(targetArtist) &&
                   (na == targetArtist || targetArtist.Contains(na) || na.Contains(targetArtist));
        });

        if (!artistMatch)
            return 0;

        return exactTitle ? 10 : 6;
    }

    private sealed record AmllIndexEntry(
        string RawLyricFile,
        List<string> Titles,
        List<string> Artists);

    private static async Task<LyricsInfo?> GetNetEaseAsync(
        TrackInfo track)
    {
        try
        {
            string query = $"{track.Title} {track.Artist}";
            using FormUrlEncodedContent body = new(new[]
            {
                new KeyValuePair<string, string>("s", query),
                new KeyValuePair<string, string>("type", "1"),
                new KeyValuePair<string, string>("limit", "5")
            });

            using HttpResponseMessage searchResponse =
                await NetEaseHttp.PostAsync("https://music.163.com/api/cloudsearch/pc", body);
            if (!searchResponse.IsSuccessStatusCode)
                return null;

            string searchJson = await searchResponse.Content.ReadAsStringAsync();
            NetEaseSearchResponse? search =
                JsonSerializer.Deserialize<NetEaseSearchResponse>(searchJson, JsonOptions);

            List<NetEaseSong>? songs = search?.Result?.Songs;
            if (songs == null || songs.Count == 0)
                return null;

            NetEaseSong? bestSong = songs
                .Select(song => (Song: song, Score: ScoreNetEaseSong(song, track)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Song)
                .FirstOrDefault();

            if (bestSong == null || bestSong.Id <= 0)
                return null;

            string lyricUrl =
                $"https://music.163.com/api/song/lyric/v1?id={bestSong.Id}&cp=false&tv=0&lv=0&rv=0&kv=0&yv=0&ytv=0&yrv=0";

            using HttpResponseMessage lyricResponse = await NetEaseHttp.GetAsync(lyricUrl);
            if (!lyricResponse.IsSuccessStatusCode)
                return null;

            string lyricJson = await lyricResponse.Content.ReadAsStringAsync();
            NetEaseLyricResponse? payload =
                JsonSerializer.Deserialize<NetEaseLyricResponse>(lyricJson, JsonOptions);

            string? yrc = payload?.Yrc?.Lyric;
            if (!string.IsNullOrWhiteSpace(yrc))
            {
                List<LyricLine> yrcLines = ParseYrc(yrc);
                if (yrcLines.Count > 0)
                {
                    AttachLrcRomanization(yrcLines, payload?.Romalrc?.Lyric);
                    return new LyricsInfo
                    {
                        TrackName = bestSong.Name ?? track.Title,
                        ArtistName = bestSong.Ar?.FirstOrDefault()?.Name ?? track.Artist,
                        ProviderName = "NetEase YRC",
                        TimedLines = yrcLines
                    };
                }
            }

            string? lrc = payload?.Lrc?.Lyric;
            if (!string.IsNullOrWhiteSpace(lrc))
            {
                List<LyricLine> lrcLines = new LrcParser().Parse(lrc);
                if (lrcLines.Count > 0)
                {
                    AttachLrcRomanization(lrcLines, payload?.Romalrc?.Lyric);
                    return new LyricsInfo
                    {
                        TrackName = bestSong.Name ?? track.Title,
                        ArtistName = bestSong.Ar?.FirstOrDefault()?.Name ?? track.Artist,
                        ProviderName = "NetEase",
                        SyncedLyrics = lrc,
                        TimedLines = lrcLines
                    };
                }
            }

            return null;
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is TaskCanceledException ||
            ex is JsonException)
        {
            return null;
        }
    }

    private static int ScoreNetEaseSong(NetEaseSong song, TrackInfo track)
    {
        string songTitle = song.Name ?? "";
        string targetCore = NormalizeCoreTitle(track.Title);
        string songCore = NormalizeCoreTitle(songTitle);

        int score = 0;
        if (Normalize(songTitle) == Normalize(track.Title))
            score += 6;
        else if (!string.IsNullOrEmpty(targetCore) && songCore == targetCore)
            score += 4;
        else
            return 0;

        string targetArtist = Normalize(track.Artist);
        bool artistMatch = (song.Ar ?? new()).Any(a =>
        {
            string na = Normalize(a.Name ?? "");
            return !string.IsNullOrEmpty(na) &&
                   !string.IsNullOrEmpty(targetArtist) &&
                   (na == targetArtist || targetArtist.Contains(na) || na.Contains(targetArtist));
        });

        if (!artistMatch)
            return 0;

        score += 4;

        if (!VersionMarkers(songTitle).SetEquals(VersionMarkers(track.Title)))
            score -= 3;

        if (track.Duration > TimeSpan.Zero && song.Dt > 0)
        {
            double diffSec = Math.Abs(song.Dt / 1000.0 - track.Duration.TotalSeconds);
            if (diffSec <= 5) score += 3;
            else if (diffSec <= 15) score += 1;
            else if (diffSec > 25) return 0;
        }

        return score;
    }

    private static List<LyricLine> ParseYrc(string content)
    {
        List<LyricLine> lines = new();
        Regex lineRegex = new(@"^\[(?<start>\d+),(?<dur>\d+)\](?<rest>.*)$");
        Regex wordRegex = new(@"\((?<start>\d+),(?<dur>\d+),\d+\)(?<text>[^(]*)");

        using StringReader reader = new(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            string trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("{", StringComparison.Ordinal))
                continue;

            Match lineMatch = lineRegex.Match(trimmed);
            if (!lineMatch.Success)
                continue;

            if (!long.TryParse(lineMatch.Groups["start"].Value, out long lineStartMs) ||
                !long.TryParse(lineMatch.Groups["dur"].Value, out long lineDurMs))
            {
                continue;
            }

            string rest = lineMatch.Groups["rest"].Value;
            List<LyricWord> words = new();

            foreach (Match wordMatch in wordRegex.Matches(rest))
            {
                if (!long.TryParse(wordMatch.Groups["start"].Value, out long wStartMs) ||
                    !long.TryParse(wordMatch.Groups["dur"].Value, out long wDurMs))
                {
                    continue;
                }

                string wText = wordMatch.Groups["text"].Value;
                if (string.IsNullOrEmpty(wText))
                    continue;

                words.Add(new LyricWord
                {
                    Timestamp = TimeSpan.FromMilliseconds(wStartMs),
                    Duration = wDurMs > 0 ? TimeSpan.FromMilliseconds(wDurMs) : TimeSpan.Zero,
                    Text = wText
                });
            }

            string fullText = string.Concat(words.Select(w => w.Text)).Trim();
            if (string.IsNullOrWhiteSpace(fullText))
                continue;

            TimeSpan start = TimeSpan.FromMilliseconds(lineStartMs);
            TimeSpan end = lineDurMs > 0
                ? start + TimeSpan.FromMilliseconds(lineDurMs)
                : TimeSpan.Zero;

            lines.Add(new LyricLine
            {
                Timestamp = start,
                EndTimestamp = end,
                Text = fullText,
                Words = words
            });
        }

        return lines
            .OrderBy(l => l.Timestamp)
            .ToList();
    }

    private sealed class NetEaseSearchResponse
    {
        public NetEaseSearchResult? Result { get; set; }
    }

    private sealed class NetEaseSearchResult
    {
        public List<NetEaseSong>? Songs { get; set; }
    }

    private sealed class NetEaseSong
    {
        public long Id { get; set; }
        public string? Name { get; set; }
        public long Dt { get; set; }
        public List<NetEaseArtist>? Ar { get; set; }
    }

    private sealed class NetEaseArtist
    {
        public string? Name { get; set; }
    }

    private static void AttachLrcRomanization(
        List<LyricLine> lines,
        string? romalrc)
    {
        if (lines.Count == 0 || string.IsNullOrWhiteSpace(romalrc))
            return;

        List<LyricLine> romanLines = new LrcParser().Parse(romalrc);
        if (romanLines.Count == 0)
            return;

        foreach (LyricLine line in lines)
        {
            if (line.IsBackingVocal || !string.IsNullOrWhiteSpace(line.RomanizedText))
                continue;

            LyricLine? bestMatch = romanLines
                .Where(r => Math.Abs((r.Timestamp - line.Timestamp).TotalMilliseconds) <= 800)
                .OrderBy(r => Math.Abs((r.Timestamp - line.Timestamp).TotalMilliseconds))
                .FirstOrDefault();

            if (bestMatch != null && !string.IsNullOrWhiteSpace(bestMatch.Text))
            {
                line.RomanizedText = bestMatch.Text.Trim();
            }
        }
    }

    private sealed class NetEaseLyricResponse
    {
        public NetEaseLyricData? Lrc { get; set; }
        public NetEaseLyricData? Yrc { get; set; }
        public NetEaseLyricData? Romalrc { get; set; }
    }

    private sealed class NetEaseLyricData
    {
        public string? Lyric { get; set; }
    }

    private static async Task<LyricsInfo?> GetLiriqoAsync(
        TrackInfo track)
    {
        string url =
            "https://api.liriqo-alfarrizi.my.id/v1/lyrics" +
            $"?title={Uri.EscapeDataString(track.Title)}" +
            $"&artist={Uri.EscapeDataString(track.Artist)}";

        if (!string.IsNullOrWhiteSpace(track.Album))
            url += $"&album={Uri.EscapeDataString(track.Album)}";

        if (track.Duration > TimeSpan.Zero)
            url += $"&duration={(int)Math.Round(track.Duration.TotalSeconds)}";

        try
        {
            using HttpResponseMessage response =
                await LiriqoHttp.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                return null;

            string json = await response.Content.ReadAsStringAsync();
            LiriqoResponse? payload =
                JsonSerializer.Deserialize<LiriqoResponse>(
                    json,
                    JsonOptions
                );

            LiriqoTrack? source = payload?.Primary;
            if (source == null)
                return null;

            List<LyricLine> lines = ParseLiriqoLines(source.Timed);
            if (lines.Count == 0 && string.IsNullOrWhiteSpace(source.Plain))
                return null;

            return new LyricsInfo
            {
                TrackName = source.Title ?? track.Title,
                ArtistName = source.Artist ?? track.Artist,
                ProviderName = "LiriQo",
                TimedLines = lines,
                PlainLyrics = source.Plain ?? ""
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

    private static List<LyricLine> ParseLiriqoLines(
        List<LiriqoLine>? sourceLines)
    {
        List<LyricLine> lines = new();
        if (sourceLines == null || sourceLines.Count == 0)
            return lines;

        foreach (LiriqoLine source in sourceLines)
        {
            if (source.IsInstrumental == true || source.IsCue == true)
                continue;

            if (source.Start is < 0 or > 86400000)
                continue;

            List<LyricWord> words = new();
            List<LiriqoWord> rawWords = (source.Words ?? new())
                .Where(w =>
                    w.Start.HasValue &&
                    w.Start.Value >= 0 &&
                    w.Start.Value <= 86400000 &&
                    !string.IsNullOrEmpty(w.Text))
                .OrderBy(w => w.Start!.Value)
                .ToList();

            string lineText = source.Text?.Trim() ?? "";
            int cursor = 0;

            for (int i = 0; i < rawWords.Count; i++)
            {
                LiriqoWord w = rawWords[i];
                TimeSpan wStart = TimeSpan.FromMilliseconds(w.Start!.Value);
                TimeSpan wEnd = w.End.HasValue && w.End.Value > w.Start.Value
                    ? TimeSpan.FromMilliseconds(w.End.Value)
                    : wStart;

                string wText = w.Text!;
                if (!string.IsNullOrEmpty(lineText))
                {
                    int matchIdx = cursor < lineText.Length
                        ? lineText.IndexOf(wText, cursor, StringComparison.Ordinal)
                        : -1;
                    if (matchIdx >= cursor && matchIdx - cursor <= 3)
                    {
                        cursor = matchIdx + wText.Length;
                        if (cursor < lineText.Length && char.IsWhiteSpace(lineText[cursor]))
                        {
                            while (cursor < lineText.Length && char.IsWhiteSpace(lineText[cursor]))
                                cursor++;

                            if (!char.IsWhiteSpace(wText[^1]))
                                wText += " ";
                        }
                    }
                }
                else if (i < rawWords.Count - 1 &&
                         wText.Length > 0 &&
                         !char.IsWhiteSpace(wText[^1]) &&
                         !char.IsWhiteSpace(rawWords[i + 1].Text![0]))
                {
                    wText += " ";
                }

                words.Add(new LyricWord
                {
                    Timestamp = wStart,
                    Duration = wEnd > wStart ? wEnd - wStart : TimeSpan.Zero,
                    Text = wText
                });
            }

            string text = !string.IsNullOrWhiteSpace(source.Text)
                ? source.Text.Trim()
                : string.Concat(words.Select(w => w.Text)).Trim();

            if (string.IsNullOrWhiteSpace(text))
                continue;

            TimeSpan start = source.Start.HasValue
                ? TimeSpan.FromMilliseconds(source.Start.Value)
                : words.Count > 0 ? words[0].Timestamp : TimeSpan.Zero;

            TimeSpan end = source.End.HasValue && source.End.Value > (source.Start ?? 0)
                ? TimeSpan.FromMilliseconds(source.End.Value)
                : TimeSpan.Zero;

            lines.Add(new LyricLine
            {
                Timestamp = start,
                EndTimestamp = end,
                Text = text,
                IsBackingVocal = source.IsBackground == true,
                Agent = (source.Agent ?? "").Trim(),
                Words = words
            });
        }

        return lines
            .OrderBy(l => l.Timestamp)
            .ThenBy(l => l.IsBackingVocal)
            .ToList();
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
        List<(TimeSpan Timestamp, string Text)> romanEntries = new();

        foreach (XElement paragraph in document
                     .Descendants()
                     .Where(element => element.Name.LocalName == "p"))
        {
            TimeSpan? lineTimestamp =
                ParseTtmlTime(paragraph.Attribute("begin")?.Value);
            TimeSpan? lineEndTimestamp =
                ParseTtmlTime(paragraph.Attribute("end")?.Value);

            string? paragraphRole = GetTtmlRole(paragraph);
            if (paragraphRole == "x-translation")
                continue;

            if (paragraphRole == "x-roman")
            {
                string roman = CollectTtmlText(paragraph, allowBackingRole: true).Trim();
                if (!string.IsNullOrWhiteSpace(roman) && lineTimestamp.HasValue)
                    romanEntries.Add((lineTimestamp.Value, roman));
                continue;
            }

            bool isParagraphBg = paragraphRole == "x-bg";
            List<LyricWord> words = new();
            CollectTtmlWords(paragraph, words, allowBackingRole: isParagraphBg);
            if (words.Count > 0)
                words[^1].Text = words[^1].Text.TrimEnd();

            string text = CollectTtmlText(paragraph, allowBackingRole: isParagraphBg).Trim();
            if (string.IsNullOrWhiteSpace(text) && words.Count > 0)
                text = string.Concat(words.Select(word => word.Text)).Trim();

            if (!string.IsNullOrWhiteSpace(text))
            {
                TimeSpan start = lineTimestamp ??
                    (words.Count > 0 ? words[0].Timestamp : TimeSpan.Zero);
                TimeSpan end = ResolveTtmlEndTimestamp(start, lineEndTimestamp, words);

                string? agent = GetTtmlAgent(paragraph);
                lines.Add(new LyricLine
                {
                    Timestamp = start,
                    EndTimestamp = end,
                    Text = text,
                    IsBackingVocal = isParagraphBg,
                    Agent = agent ?? "",
                    Words = words
                });
            }

            if (!isParagraphBg)
            {
                CollectTtmlBackingVocals(
                    paragraph,
                    lineTimestamp,
                    lineEndTimestamp,
                    lines
                );
            }
        }

        foreach ((TimeSpan romanTime, string romanText) in romanEntries)
        {
            LyricLine? target = lines
                .Where(l => !l.IsBackingVocal &&
                            string.IsNullOrWhiteSpace(l.RomanizedText) &&
                            Math.Abs((l.Timestamp - romanTime).TotalMilliseconds) <= 500)
                .OrderBy(l => Math.Abs((l.Timestamp - romanTime).TotalMilliseconds))
                .FirstOrDefault();

            if (target != null)
                target.RomanizedText = romanText;
        }

        return lines
            .OrderBy(line => line.Timestamp)
            .ThenBy(line => line.IsBackingVocal)
            .ToList();
    }

    private static string? GetTtmlRole(XElement element)
    {
        return element.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "role")
            ?.Value;
    }

    private static string? GetTtmlAgent(XElement element)
    {
        return element.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "agent")
            ?.Value
            ?.Trim();
    }

    private static TimeSpan ResolveTtmlEndTimestamp(
        TimeSpan start,
        TimeSpan? explicitEnd,
        List<LyricWord> words)
    {
        if (explicitEnd.HasValue && explicitEnd.Value > start)
            return explicitEnd.Value;

        if (words.Count > 0)
        {
            LyricWord last = words[^1];
            TimeSpan lastEnd = last.Timestamp +
                (last.Duration > TimeSpan.Zero ? last.Duration : TimeSpan.FromMilliseconds(450));
            if (lastEnd > start)
                return lastEnd;
        }

        return start + TimeSpan.FromSeconds(3);
    }

    private static void CollectTtmlBackingVocals(
        XElement element,
        TimeSpan? parentBegin,
        TimeSpan? parentEnd,
        List<LyricLine> lines)
    {
        foreach (XElement child in element.Elements())
        {
            string? role = GetTtmlRole(child);
            if (role is "x-translation" or "x-roman")
                continue;

            if (role == "x-bg")
            {
                TimeSpan? bgBegin = ParseTtmlTime(child.Attribute("begin")?.Value) ?? parentBegin;
                TimeSpan? bgEnd = ParseTtmlTime(child.Attribute("end")?.Value) ?? parentEnd;

                List<LyricWord> words = new();
                CollectTtmlWords(child, words, allowBackingRole: true);
                if (words.Count > 0)
                    words[^1].Text = words[^1].Text.TrimEnd();

                string text = CollectTtmlText(child, allowBackingRole: true).Trim();
                if (string.IsNullOrWhiteSpace(text) && words.Count > 0)
                    text = string.Concat(words.Select(word => word.Text)).Trim();

                if (!string.IsNullOrWhiteSpace(text))
                {
                    TimeSpan start = bgBegin ??
                        (words.Count > 0 ? words[0].Timestamp : TimeSpan.Zero);
                    TimeSpan end = ResolveTtmlEndTimestamp(start, bgEnd, words);

                    lines.Add(new LyricLine
                    {
                        Timestamp = start,
                        EndTimestamp = end,
                        Text = text,
                        IsBackingVocal = true,
                        Agent = GetTtmlAgent(child) ?? GetTtmlAgent(element) ?? "",
                        Words = words
                    });
                }

                continue;
            }

            CollectTtmlBackingVocals(child, parentBegin, parentEnd, lines);
        }
    }

    private static string CollectTtmlText(
        XElement element,
        bool allowBackingRole = false)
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

            string? role = GetTtmlRole(child);
            if (role is "x-translation" or "x-roman" ||
                (!allowBackingRole && role == "x-bg"))
            {
                continue;
            }

            text.Append(CollectTtmlText(child, allowBackingRole));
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
        List<LyricWord> words,
        bool allowBackingRole = false)
    {
        foreach (XNode node in element.Nodes())
        {
            if (node is XElement child)
            {
                string? role = GetTtmlRole(child);
                if (role is "x-translation" or "x-roman" ||
                    (!allowBackingRole && role == "x-bg"))
                {
                    continue;
                }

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
                        TimeSpan duration = endTimestamp > timestamp
                            ? endTimestamp.Value - timestamp.Value
                            : TimeSpan.Zero;

                        AddTtmlWordOrSubdivideCjk(words, child.Value, timestamp.Value, duration);
                    }
                }
                else
                {
                    CollectTtmlWords(child, words, allowBackingRole);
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

    private static void AddTtmlWordOrSubdivideCjk(
        List<LyricWord> words,
        string rawText,
        TimeSpan start,
        TimeSpan duration)
    {
        string trimmed = rawText.Trim();
        int cjkCount = trimmed.Count(IsCjkOrKanaOrHangul);

        // Some providers (e.g. lrc.red for Chinese tracks) wrap an entire CJK clause
        // in one <span>; split it proportionally per character for smooth word-sync.
        if (duration > TimeSpan.Zero && cjkCount >= 2 && !trimmed.Contains(' '))
        {
            List<string> elements = new();
            TextElementEnumerator enumerator = StringInfo.GetTextElementEnumerator(trimmed);
            while (enumerator.MoveNext())
            {
                elements.Add((string)enumerator.Current!);
            }

            if (elements.Count >= 2)
            {
                long tickPerChar = duration.Ticks / elements.Count;
                for (int i = 0; i < elements.Count; i++)
                {
                    TimeSpan charStart = start + TimeSpan.FromTicks(tickPerChar * i);
                    TimeSpan charDur = i == elements.Count - 1
                        ? (start + duration) - charStart
                        : TimeSpan.FromTicks(tickPerChar);
                    words.Add(new LyricWord
                    {
                        Timestamp = charStart,
                        Duration = charDur > TimeSpan.Zero ? charDur : TimeSpan.Zero,
                        Text = elements[i]
                    });
                }

                string trailing = rawText[rawText.TrimEnd().Length..];
                if (trailing.Length > 0 && words.Count > 0)
                    words[^1].Text += trailing;
                return;
            }
        }

        words.Add(new LyricWord
        {
            Timestamp = start,
            Duration = duration,
            Text = rawText
        });
    }

    private static bool IsCjkOrKanaOrHangul(char c)
    {
        return c is (>= '\u4E00' and <= '\u9FFF')
                 or (>= '\u3400' and <= '\u4DBF')
                 or (>= '\u3040' and <= '\u30FF')
                 or (>= '\uAC00' and <= '\uD7A3');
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

            TimeSpan endTimestamp = TimeSpan.Zero;
            if (source.Duration is > 0)
            {
                endTimestamp = timestamp + TimeSpan.FromMilliseconds(source.Duration.Value);
            }
            else if (words.Count > 0)
            {
                LyricWord last = words[^1];
                TimeSpan lastEnd = last.Timestamp +
                    (last.Duration > TimeSpan.Zero ? last.Duration : TimeSpan.FromMilliseconds(450));
                if (lastEnd > timestamp)
                    endTimestamp = lastEnd;
            }

            bool isBacking = source.IsBackground == true || source.Background == true;

            lines.Add(new LyricLine
            {
                Timestamp = timestamp,
                EndTimestamp = endTimestamp,
                Text = text,
                IsBackingVocal = isBacking,
                Words = words
            });
        }

        return lines
            .OrderBy(line => line.Timestamp)
            .ThenBy(line => line.IsBackingVocal)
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
        public long? Duration { get; set; }
        public string? Text { get; set; }
        public bool? IsBackground { get; set; }
        public bool? Background { get; set; }

        [JsonPropertyName("syllabus")]
        public List<LyricsPlusWord>? Syllabus { get; set; }
    }

    private sealed class LyricsPlusWord
    {
        public long? Time { get; set; }
        public long? Duration { get; set; }
        public string? Text { get; set; }
    }

    private sealed class LiriqoResponse
    {
        public LiriqoTrack? Primary { get; set; }
    }

    private sealed class LiriqoTrack
    {
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public string? Plain { get; set; }
        public List<LiriqoLine>? Timed { get; set; }
    }

    private sealed class LiriqoLine
    {
        public string? Text { get; set; }
        public long? Start { get; set; }
        public long? End { get; set; }
        public List<LiriqoWord>? Words { get; set; }
        public bool? IsCue { get; set; }
        public bool? IsInstrumental { get; set; }
        public bool? IsBackground { get; set; }
        public string? Agent { get; set; }
    }

    private sealed class LiriqoWord
    {
        public string? Text { get; set; }
        public long? Start { get; set; }
        public long? End { get; set; }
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
