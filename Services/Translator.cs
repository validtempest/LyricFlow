using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LyricFlow.Models;

namespace LyricFlow.Services;

public static class Translator
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private const int MaxCacheEntries = 1000;
    private static readonly ConcurrentDictionary<string, string> MyMemoryCache = new(StringComparer.Ordinal);
    private static DateTime _myMemoryCooldownUntilUtc = DateTime.MinValue;

    private static readonly Regex MarkerRegex = new(
        @"\[\s*\[\s*(\d+)\s*\]\s*\]",
        RegexOptions.Compiled);

    static Translator()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("LyricFlow/1.0");
    }

    public static async Task TranslateLinesAsync(
        IList<LyricLine> lines,
        string targetLanguage = "id",
        CancellationToken cancellationToken = default)
    {
        if (lines == null || lines.Count == 0)
            return;

        if (!Romanizer.IsGoogleRateLimited)
        {
            await TranslateWithGoogleAsync(lines, targetLanguage, cancellationToken);
        }

        // Automatic fallback to MyMemory for any lines still missing translation
        bool anyMissing = false;
        foreach (LyricLine line in lines)
        {
            if (!string.IsNullOrWhiteSpace(line.Text) &&
                string.IsNullOrWhiteSpace(line.TranslatedText))
            {
                anyMissing = true;
                break;
            }
        }

        if (anyMissing)
        {
            await TranslateWithMyMemoryFallbackAsync(lines, targetLanguage, cancellationToken);
        }
    }

    public static async Task TranslateWithMyMemoryFallbackAsync(
        IList<LyricLine> lines,
        string targetLanguage = "id",
        CancellationToken cancellationToken = default)
    {
        if (lines == null || lines.Count == 0 || DateTime.UtcNow < _myMemoryCooldownUntilUtc)
            return;

        string sourceLang = MapScriptToLangCode(Romanizer.DetectScript(lines));
        if (string.Equals(sourceLang, targetLanguage, StringComparison.OrdinalIgnoreCase))
            return;

        for (int i = 0; i < lines.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested || DateTime.UtcNow < _myMemoryCooldownUntilUtc)
                break;

            LyricLine line = lines[i];
            string key = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(key) || !string.IsNullOrWhiteSpace(line.TranslatedText))
                continue;

            string cacheKey = $"{sourceLang}|{targetLanguage}|{key}";
            if (MyMemoryCache.TryGetValue(cacheKey, out string? cached))
            {
                line.TranslatedText = cached;
                continue;
            }

            try
            {
                string url =
                    "https://api.mymemory.translated.net/get" +
                    $"?q={Uri.EscapeDataString(key)}" +
                    $"&langpair={Uri.EscapeDataString($"{sourceLang}|{targetLanguage}")}";

                using HttpResponseMessage response = await Http.GetAsync(url, cancellationToken);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    _myMemoryCooldownUntilUtc = DateTime.UtcNow + TimeSpan.FromMinutes(2);
                    break;
                }

                if (!response.IsSuccessStatusCode)
                    continue;

                string json = await response.Content.ReadAsStringAsync(cancellationToken);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("responseStatus", out JsonElement statusEl) &&
                    statusEl.ValueKind == JsonValueKind.Number &&
                    statusEl.GetInt32() == 429)
                {
                    _myMemoryCooldownUntilUtc = DateTime.UtcNow + TimeSpan.FromMinutes(2);
                    break;
                }

                if (!root.TryGetProperty("responseData", out JsonElement dataEl) ||
                    !dataEl.TryGetProperty("translatedText", out JsonElement textEl) ||
                    textEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string translated = (textEl.GetString() ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(translated) &&
                    !translated.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(translated, key, StringComparison.OrdinalIgnoreCase))
                {
                    line.TranslatedText = translated;
                    if (MyMemoryCache.Count >= MaxCacheEntries)
                        MyMemoryCache.Clear();
                    MyMemoryCache[cacheKey] = translated;
                }
            }
            catch (Exception ex) when (
                ex is HttpRequestException ||
                ex is OperationCanceledException ||
                ex is JsonException)
            {
                // Keep UI responsive on transient errors
            }
        }
    }

    private static string MapScriptToLangCode(LyricScript script)
    {
        return script switch
        {
            LyricScript.Japanese => "ja",
            LyricScript.Chinese => "zh-CN",
            LyricScript.Korean => "ko",
            LyricScript.Cyrillic => "ru",
            LyricScript.Greek => "el",
            LyricScript.Thai => "th",
            LyricScript.Arabic => "ar",
            LyricScript.Indic => "hi",
            LyricScript.Hebrew => "he",
            _ => "en"
        };
    }

    private static async Task TranslateWithGoogleAsync(
        IList<LyricLine> lines,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        List<int> pendingIndices = new();
        for (int i = 0; i < lines.Count; i++)
        {
            LyricLine line = lines[i];
            if (string.IsNullOrWhiteSpace(line.Text) ||
                !string.IsNullOrWhiteSpace(line.TranslatedText))
            {
                continue;
            }

            pendingIndices.Add(i);
        }

        const int chunkSize = 65;
        for (int offset = 0; offset < pendingIndices.Count; offset += chunkSize)
        {
            if (cancellationToken.IsCancellationRequested || Romanizer.IsGoogleRateLimited)
                break;

            int count = Math.Min(chunkSize, pendingIndices.Count - offset);
            List<int> chunk = pendingIndices.GetRange(offset, count);

            StringBuilder sb = new();
            for (int j = 0; j < chunk.Count; j++)
            {
                if (j > 0) sb.Append('\n');
                sb.Append("[[").Append(j).Append("]] ").Append(lines[chunk[j]].Text.Trim());
            }

            try
            {
                (string? translated, string? detectedLang) =
                    await RequestTranslationAsync(sb.ToString(), targetLanguage, cancellationToken);

                if (string.IsNullOrWhiteSpace(translated))
                    continue;

                if (string.Equals(detectedLang, targetLanguage, StringComparison.OrdinalIgnoreCase))
                    break;

                MatchCollection matches = MarkerRegex.Matches(translated);
                for (int m = 0; m < matches.Count; m++)
                {
                    if (!int.TryParse(matches[m].Groups[1].Value, out int localIdx) ||
                        localIdx < 0 ||
                        localIdx >= chunk.Count)
                    {
                        continue;
                    }

                    int start = matches[m].Index + matches[m].Length;
                    int end = m + 1 < matches.Count ? matches[m + 1].Index : translated.Length;
                    string segment = Regex.Replace(
                        translated.Substring(start, end - start).Replace("\r", " ").Replace("\n", " "),
                        @"\s{2,}",
                        " ").Trim();

                    LyricLine targetLine = lines[chunk[localIdx]];
                    if (!string.IsNullOrWhiteSpace(segment) &&
                        !string.Equals(segment, targetLine.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        targetLine.TranslatedText = segment;
                    }
                }
            }
            catch (Exception ex) when (
                ex is HttpRequestException ||
                ex is OperationCanceledException ||
                ex is JsonException)
            {
                // Ignore transient errors so fallback can run
            }
        }
    }

    private static async Task<(string? Text, string? DetectedLang)> RequestTranslationAsync(
        string text,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        using FormUrlEncodedContent content = new(new[]
        {
            new KeyValuePair<string, string>("client", "gtx"),
            new KeyValuePair<string, string>("sl", "auto"),
            new KeyValuePair<string, string>("tl", targetLanguage),
            new KeyValuePair<string, string>("dt", "t"),
            new KeyValuePair<string, string>("q", text)
        });

        using HttpResponseMessage response = await Http.PostAsync(
            "https://translate.googleapis.com/translate_a/single",
            content,
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            Romanizer.MarkGoogleRateLimited();
            return (null, null);
        }

        if (!response.IsSuccessStatusCode)
            return (null, null);

        string json = await response.Content.ReadAsStringAsync(cancellationToken);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            return (null, null);

        string? detectedLang = root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String
            ? root[2].GetString()
            : null;

        JsonElement sentences = root[0];
        if (sentences.ValueKind != JsonValueKind.Array)
            return (null, detectedLang);

        StringBuilder result = new();
        foreach (JsonElement sentence in sentences.EnumerateArray())
        {
            if (sentence.ValueKind != JsonValueKind.Array || sentence.GetArrayLength() == 0)
                continue;

            JsonElement part = sentence[0];
            if (part.ValueKind == JsonValueKind.String)
            {
                result.Append(part.GetString());
            }
        }

        return (result.Length > 0 ? result.ToString() : null, detectedLang);
    }
}
