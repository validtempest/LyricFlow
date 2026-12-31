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
using ChinesePinyinConverter;
using Kawazu;
using LyricFlow.Models;

namespace LyricFlow.Services;

public enum LyricScript
{
    Latin,
    Japanese,
    Korean,
    Chinese,
    Cyrillic,
    Greek,
    Thai,
    Arabic,
    Indic,
    Hebrew
}

public static class Romanizer
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly SemaphoreSlim KawazuLock = new(1, 1);
    private static KawazuConverter? _kawazuConverter;
    private static bool _kawazuInitFailed;

    private const int MaxCacheEntries = 1000;
    private static readonly ConcurrentDictionary<string, string> RomanCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> TranslationCache = new(StringComparer.Ordinal);

    private static void CacheSet(ConcurrentDictionary<string, string> cache, string key, string value)
    {
        if (cache.Count >= MaxCacheEntries)
            cache.Clear();
        cache[key] = value;
    }
    private static DateTime _googleCooldownUntilUtc = DateTime.MinValue;

    private static readonly Regex MarkerRegex = new(
        @"\[\s*\[\s*(\d+)\s*\]\s*\]",
        RegexOptions.Compiled);

    private static readonly Regex TildeElongationRegex = new(
        @"([aeiouAEIOU])~([aeiouAEIOU])",
        RegexOptions.Compiled);

    static Romanizer()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
    }

    public static bool IsGoogleRateLimited => DateTime.UtcNow < _googleCooldownUntilUtc;

    public static void MarkGoogleRateLimited(TimeSpan? cooldown = null)
    {
        _googleCooldownUntilUtc = DateTime.UtcNow + (cooldown ?? TimeSpan.FromSeconds(60));
    }

    private static readonly string[] HangulInitials =
    {
        "g", "kk", "n", "d", "tt", "r", "m", "b", "pp", "s",
        "ss", "", "j", "jj", "ch", "k", "t", "p", "h"
    };

    private static readonly string[] HangulMedials =
    {
        "a", "ae", "ya", "yae", "eo", "e", "yeo", "ye", "o", "wa",
        "wae", "oe", "yo", "u", "wo", "we", "wi", "yu", "eu", "ui", "i"
    };

    private static readonly string[] HangulFinals =
    {
        "", "k", "k", "k", "n", "n", "n", "t", "l", "k",
        "m", "l", "l", "l", "p", "l", "m", "p", "p", "t",
        "t", "ng", "t", "t", "k", "t", "p", "t"
    };

    private static readonly Dictionary<string, string> KanaDigraphs = new()
    {
        // Hiragana digraphs
        ["きゃ"] = "kya", ["きゅ"] = "kyu", ["きょ"] = "kyo",
        ["しゃ"] = "sha", ["しゅ"] = "shu", ["しょ"] = "sho",
        ["ちゃ"] = "cha", ["ちゅ"] = "chu", ["ちょ"] = "cho",
        ["にゃ"] = "nya", ["にゅ"] = "nyu", ["にょ"] = "nyo",
        ["ひゃ"] = "hya", ["ひゅ"] = "hyu", ["ひょ"] = "hyo",
        ["みゃ"] = "mya", ["みゅ"] = "myu", ["みょ"] = "myo",
        ["りゃ"] = "rya", ["りゅ"] = "ryu", ["りょ"] = "ryo",
        ["ぎゃ"] = "gya", ["ぎゅ"] = "gyu", ["ぎょ"] = "gyo",
        ["じゃ"] = "ja",  ["じゅ"] = "ju",  ["じょ"] = "jo",
        ["ぢゃ"] = "ja",  ["ぢゅ"] = "ju",  ["ぢょ"] = "jo",
        ["びゃ"] = "bya", ["びゅ"] = "byu", ["びょ"] = "byo",
        ["ぴゃ"] = "pya", ["ぴゅ"] = "pyu", ["ぴょ"] = "pyo",
        // Katakana digraphs
        ["キャ"] = "kya", ["キュ"] = "kyu", ["キョ"] = "kyo",
        ["シャ"] = "sha", ["シュ"] = "shu", ["ショ"] = "sho",
        ["チャ"] = "cha", ["チュ"] = "chu", ["チョ"] = "cho",
        ["ニャ"] = "nya", ["ニュ"] = "nyu", ["ニョ"] = "nyo",
        ["ヒャ"] = "hya", ["ヒュ"] = "hyu", ["ヒョ"] = "hyo",
        ["ミャ"] = "mya", ["ミュ"] = "myu", ["ミョ"] = "myo",
        ["リャ"] = "rya", ["リュ"] = "ryu", ["リョ"] = "ryo",
        ["ギャ"] = "gya", ["ギュ"] = "gyu", ["ギョ"] = "gyo",
        ["ジャ"] = "ja",  ["ジュ"] = "ju",  ["ジョ"] = "jo",
        ["ヂャ"] = "ja",  ["ヂュ"] = "ju",  ["ヂョ"] = "jo",
        ["ビャ"] = "bya", ["ビュ"] = "byu", ["ビョ"] = "byo",
        ["ピャ"] = "pya", ["ピュ"] = "pyu", ["ピョ"] = "pyo",
        // Extended Katakana loanword digraphs
        ["ファ"] = "fa", ["フィ"] = "fi", ["フェ"] = "fe", ["フォ"] = "fo",
        ["ティ"] = "ti", ["ディ"] = "di", ["ウィ"] = "wi", ["ウェ"] = "we",
        ["ウォ"] = "wo", ["シェ"] = "she", ["ジェ"] = "je", ["チェ"] = "che",
        ["ヴァ"] = "va", ["ヴィ"] = "vi", ["ヴェ"] = "ve", ["ヴォ"] = "vo"
    };

    private static readonly Dictionary<char, string> KanaMap = new()
    {
        // Hiragana
        ['あ'] = "a", ['い'] = "i", ['う'] = "u", ['え'] = "e", ['お'] = "o",
        ['ぁ'] = "a", ['ぃ'] = "i", ['ぅ'] = "u", ['ぇ'] = "e", ['ぉ'] = "o",
        ['か'] = "ka", ['き'] = "ki", ['く'] = "ku", ['け'] = "ke", ['こ'] = "ko",
        ['さ'] = "sa", ['し'] = "shi", ['す'] = "su", ['せ'] = "se", ['そ'] = "so",
        ['た'] = "ta", ['ち'] = "chi", ['つ'] = "tsu", ['て'] = "te", ['と'] = "to",
        ['な'] = "na", ['に'] = "ni", ['ぬ'] = "nu", ['ね'] = "ne", ['の'] = "no",
        ['は'] = "ha", ['ひ'] = "hi", ['ふ'] = "fu", ['へ'] = "he", ['ほ'] = "ho",
        ['ま'] = "ma", ['み'] = "mi", ['む'] = "mu", ['め'] = "me", ['も'] = "mo",
        ['や'] = "ya", ['ゆ'] = "yu", ['よ'] = "yo",
        ['ゃ'] = "ya", ['ゅ'] = "yu", ['ょ'] = "yo",
        ['ら'] = "ra", ['り'] = "ri", ['る'] = "ru", ['れ'] = "re", ['ろ'] = "ro",
        ['わ'] = "wa", ['ゐ'] = "i", ['ゑ'] = "e", ['を'] = "o", ['ん'] = "n",
        ['が'] = "ga", ['ぎ'] = "gi", ['ぐ'] = "gu", ['げ'] = "ge", ['ご'] = "go",
        ['ざ'] = "za", ['じ'] = "ji", ['ず'] = "zu", ['ぜ'] = "ze", ['ぞ'] = "zo",
        ['だ'] = "da", ['ぢ'] = "ji", ['づ'] = "zu", ['で'] = "de", ['ど'] = "do",
        ['ば'] = "ba", ['び'] = "bi", ['ぶ'] = "bu", ['べ'] = "be", ['ぼ'] = "bo",
        ['ぱ'] = "pa", ['ぴ'] = "pi", ['ぷ'] = "pu", ['ぺ'] = "pe", ['ぽ'] = "po",
        // Katakana
        ['ア'] = "a", ['イ'] = "i", ['ウ'] = "u", ['エ'] = "e", ['オ'] = "o",
        ['ァ'] = "a", ['ィ'] = "i", ['ゥ'] = "u", ['ェ'] = "e", ['ォ'] = "o",
        ['カ'] = "ka", ['キ'] = "ki", ['ク'] = "ku", ['ケ'] = "ke", ['コ'] = "ko",
        ['サ'] = "sa", ['シ'] = "shi", ['ス'] = "su", ['セ'] = "se", ['ソ'] = "so",
        ['タ'] = "ta", ['チ'] = "chi", ['ツ'] = "tsu", ['テ'] = "te", ['ト'] = "to",
        ['ナ'] = "na", ['ニ'] = "ni", ['ヌ'] = "nu", ['ネ'] = "ne", ['ノ'] = "no",
        ['ハ'] = "ha", ['ヒ'] = "hi", ['フ'] = "fu", ['ヘ'] = "he", ['ホ'] = "ho",
        ['マ'] = "ma", ['ミ'] = "mi", ['ム'] = "mu", ['メ'] = "me", ['モ'] = "mo",
        ['ヤ'] = "ya", ['ユ'] = "yu", ['ヨ'] = "yo",
        ['ャ'] = "ya", ['ュ'] = "yu", ['ョ'] = "yo",
        ['ラ'] = "ra", ['リ'] = "ri", ['ル'] = "ru", ['レ'] = "re", ['ロ'] = "ro",
        ['ワ'] = "wa", ['ヰ'] = "i", ['ヱ'] = "e", ['ヲ'] = "o", ['ン'] = "n",
        ['ガ'] = "ga", ['ギ'] = "gi", ['グ'] = "gu", ['ゲ'] = "ge", ['ゴ'] = "go",
        ['ザ'] = "za", ['ジ'] = "ji", ['ズ'] = "zu", ['ゼ'] = "ze", ['ゾ'] = "zo",
        ['ダ'] = "da", ['ヂ'] = "ji", ['ヅ'] = "zu", ['デ'] = "de", ['ド'] = "do",
        ['バ'] = "ba", ['ビ'] = "bi", ['ブ'] = "bu", ['ベ'] = "be", ['ボ'] = "bo",
        ['パ'] = "pa", ['ピ'] = "pi", ['プ'] = "pu", ['ペ'] = "pe", ['ポ'] = "po",
        ['ヴ'] = "vu"
    };

    private static readonly Dictionary<char, string> CyrillicMap = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d",
        ['е'] = "e", ['ё'] = "yo", ['ж'] = "zh", ['з'] = "z", ['и'] = "i",
        ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n",
        ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t",
        ['у'] = "u", ['ф'] = "f", ['х'] = "kh", ['ц'] = "ts", ['ч'] = "ch",
        ['ш'] = "sh", ['щ'] = "shch", ['ъ'] = "", ['ы'] = "y", ['ь'] = "",
        ['э'] = "e", ['ю'] = "yu", ['я'] = "ya",
        ['і'] = "i", ['ї'] = "yi", ['є'] = "ye", ['ґ'] = "g"
    };

    private static readonly Dictionary<char, string> GreekMap = new()
    {
        ['α'] = "a", ['β'] = "v", ['γ'] = "g", ['δ'] = "d", ['ε'] = "e",
        ['ζ'] = "z", ['η'] = "i", ['θ'] = "th", ['ι'] = "i", ['κ'] = "k",
        ['λ'] = "l", ['μ'] = "m", ['ν'] = "n", ['ξ'] = "x", ['ο'] = "o",
        ['π'] = "p", ['ρ'] = "r", ['σ'] = "s", ['ς'] = "s", ['τ'] = "t",
        ['υ'] = "y", ['φ'] = "f", ['χ'] = "ch", ['ψ'] = "ps", ['ω'] = "o",
        ['ά'] = "a", ['έ'] = "e", ['ή'] = "i", ['ί'] = "i", ['ό'] = "o",
        ['ύ'] = "y", ['ώ'] = "o", ['ϊ'] = "i", ['ϋ'] = "y", ['ΐ'] = "i", ['ΰ'] = "y"
    };

    public static bool ContainsNonLatinScript(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (char c in text)
        {
            if (IsCjk(c) || IsHangulSyllable(c) || IsKana(c) ||
                IsCyrillic(c) || IsGreek(c) || IsThai(c) ||
                IsArabic(c) || IsDevanagari(c) || IsHebrew(c))
            {
                return true;
            }
        }

        return false;
    }

    public static bool NeedsOnlineRomanization(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (char c in text)
        {
            if (IsCjk(c) || IsThai(c) || IsArabic(c) || IsDevanagari(c) || IsHebrew(c))
                return true;
        }

        return false;
    }

    public static bool ContainsTransliterableScript(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (char c in text)
        {
            if (IsHangulSyllable(c) || IsKana(c) || IsCyrillic(c) || IsGreek(c))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Detects the dominant script across all song lines following lyric-romanizer's
    /// orchestration rules: any Japanese Kana pins the entire track to Japanese so
    /// pure-Kanji lines inside a J-Pop track are never misrouted to Chinese Pinyin.
    /// </summary>
    public static LyricScript DetectScript(IList<LyricLine> lines)
    {
        if (lines == null || lines.Count == 0)
            return LyricScript.Latin;

        int cjk = 0, hangul = 0, cyrillic = 0, greek = 0, thai = 0, arabic = 0, indic = 0, hebrew = 0;
        foreach (LyricLine line in lines)
        {
            string text = line.Text ?? "";
            foreach (char c in text)
            {
                if (IsKana(c))
                    return LyricScript.Japanese;

                if (IsCjk(c)) cjk++;
                else if (IsHangulSyllable(c)) hangul++;
                else if (IsCyrillic(c)) cyrillic++;
                else if (IsGreek(c)) greek++;
                else if (IsThai(c)) thai++;
                else if (IsArabic(c)) arabic++;
                else if (IsDevanagari(c)) indic++;
                else if (IsHebrew(c)) hebrew++;
            }
        }

        int max = 0;
        LyricScript dominant = LyricScript.Latin;
        void Check(int count, LyricScript script)
        {
            if (count > max)
            {
                max = count;
                dominant = script;
            }
        }

        Check(hangul, LyricScript.Korean);
        Check(cjk, LyricScript.Chinese);
        Check(cyrillic, LyricScript.Cyrillic);
        Check(greek, LyricScript.Greek);
        Check(thai, LyricScript.Thai);
        Check(arabic, LyricScript.Arabic);
        Check(indic, LyricScript.Indic);
        Check(hebrew, LyricScript.Hebrew);

        return dominant;
    }

    private static async Task<KawazuConverter?> GetKawazuAsync()
    {
        if (_kawazuConverter != null)
            return _kawazuConverter;

        if (_kawazuInitFailed)
            return null;

        await KawazuLock.WaitAsync();
        try
        {
            if (_kawazuConverter != null)
                return _kawazuConverter;

            if (_kawazuInitFailed)
                return null;

            string? dicPath = await Task.Run(ResolveOrExtractIpaDicDirectory);
            _kawazuConverter = await Task.Run(() =>
                !string.IsNullOrWhiteSpace(dicPath)
                    ? new KawazuConverter(dicPath)
                    : new KawazuConverter());
            return _kawazuConverter;
        }
        catch
        {
            _kawazuInitFailed = true;
            return null;
        }
        finally
        {
            KawazuLock.Release();
        }
    }

    private static string? ResolveOrExtractIpaDicDirectory()
    {
        string localDir = System.IO.Path.Combine(AppContext.BaseDirectory, "IpaDic");
        if (System.IO.File.Exists(System.IO.Path.Combine(localDir, "char.bin")))
            return localDir;

        string appDataDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LyricFlow",
            "IpaDic");

        string[] requiredFiles = { "char.bin", "matrix.bin", "sys.dic", "unk.dic" };
        if (requiredFiles.All(f => System.IO.File.Exists(System.IO.Path.Combine(appDataDir, f))))
            return appDataDir;

        System.IO.Directory.CreateDirectory(appDataDir);
        const string prefix = "LyricFlow.IpaDic.";
        System.Reflection.Assembly asm = typeof(Romanizer).Assembly;

        foreach (string resName in asm.GetManifestResourceNames())
        {
            if (!resName.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            string fileName = resName[prefix.Length..];
            string targetPath = System.IO.Path.Combine(appDataDir, fileName);
            if (System.IO.File.Exists(targetPath))
                continue;

            using System.IO.Stream? stream = asm.GetManifestResourceStream(resName);
            if (stream == null)
                continue;

            string tempPath = targetPath + ".tmp";
            using (System.IO.FileStream fs = System.IO.File.Create(tempPath))
            {
                stream.CopyTo(fs);
            }
            System.IO.File.Move(tempPath, targetPath, overwrite: true);
        }

        return System.IO.File.Exists(System.IO.Path.Combine(appDataDir, "char.bin"))
            ? appDataDir
            : null;
    }

    private static async Task<string?> RomanizeJapaneseWithKawazuAsync(string text)
    {
        KawazuConverter? converter = await GetKawazuAsync();
        if (converter == null)
            return null;

        try
        {
            string romaji = await converter.Convert(
                text,
                To.Romaji,
                Mode.Spaced,
                RomajiSystem.Hepburn);

            string cleaned = Regex.Replace(romaji ?? "", @"\s{2,}", " ").Trim();
            cleaned = Regex.Replace(cleaned, @"\s*ー\s*", "");
            cleaned = cleaned.Replace(" - ", "").Replace("-", "");
            cleaned = cleaned
                .Replace("ā", "aa").Replace("Ā", "Aa")
                .Replace("ē", "ee").Replace("Ē", "Ee")
                .Replace("ī", "ii").Replace("Ī", "Ii")
                .Replace("ō", "oo").Replace("Ō", "Oo")
                .Replace("ū", "uu").Replace("Ū", "Uu");

            if (string.IsNullOrWhiteSpace(cleaned) ||
                string.Equals(cleaned, text.Trim(), StringComparison.OrdinalIgnoreCase) ||
                ContainsUnresolvedCjk(cleaned))
            {
                return null;
            }

            return cleaned;
        }
        catch
        {
            return null;
        }
    }

    public static async Task RomanizeLinesAsync(
        IList<LyricLine> lines,
        bool includeTranslation = false,
        string targetLanguage = "id",
        CancellationToken cancellationToken = default)
    {
        if (lines == null || lines.Count == 0)
            return;

        LyricScript trackScript = DetectScript(lines);
        bool isJapaneseTrack = trackScript == LyricScript.Japanese;

        List<int> onlineIndices = new();
        for (int i = 0; i < lines.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            LyricLine line = lines[i];
            string key = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(key))
                continue;

            bool needRoman = string.IsNullOrWhiteSpace(line.RomanizedText);
            bool needTrans = includeTranslation && string.IsNullOrWhiteSpace(line.TranslatedText);

            if (needRoman && RomanCache.TryGetValue(key, out string? cachedRoman))
            {
                line.RomanizedText = cachedRoman;
                needRoman = false;
            }

            if (needTrans && TranslationCache.TryGetValue($"{targetLanguage}|{key}", out string? cachedTrans))
            {
                line.TranslatedText = cachedTrans;
                needTrans = false;
            }

            // lyric-romanizer rule: preserve pure Latin lines untouched
            bool hasNonLatin = ContainsNonLatinScript(line.Text);
            if (needRoman && !hasNonLatin)
            {
                needRoman = false;
            }

            // 1. Offline Kawazu for Japanese tracks (100% local, zero HTTP 429)
            if (needRoman && (isJapaneseTrack || ContainsKana(line.Text)))
            {
                string? jpRoman = await RomanizeJapaneseWithKawazuAsync(key);
                if (!string.IsNullOrWhiteSpace(jpRoman))
                {
                    line.RomanizedText = jpRoman;
                    CacheSet(RomanCache, key, jpRoman);
                    needRoman = false;
                }
            }

            // 1b. Offline Pinyin for Chinese tracks (100% local, zero HTTP 429)
            if (needRoman && !isJapaneseTrack && trackScript == LyricScript.Chinese && ContainsCjk(line.Text))
            {
                string? pinyin = RomanizeChineseOffline(key);
                if (!string.IsNullOrWhiteSpace(pinyin))
                {
                    line.RomanizedText = pinyin;
                    CacheSet(RomanCache, key, pinyin);
                    needRoman = false;
                }
            }

            // 2. Offline transliteration for Hangul / Cyrillic / Greek / pure Kana
            if (needRoman && !NeedsOnlineRomanization(line.Text) && ContainsTransliterableScript(line.Text))
            {
                string? offline = Romanize(line.Text);
                if (!string.IsNullOrWhiteSpace(offline))
                {
                    line.RomanizedText = offline;
                    CacheSet(RomanCache, key, offline);
                    needRoman = false;
                }
            }

            if ((needRoman && NeedsOnlineRomanization(line.Text)) || needTrans)
            {
                onlineIndices.Add(i);
            }
        }

        if (onlineIndices.Count == 0)
            return;

        if (IsGoogleRateLimited)
        {
            if (includeTranslation)
                await Translator.TranslateWithMyMemoryFallbackAsync(lines, targetLanguage, cancellationToken);
            return;
        }

        // Large chunks keep a 93-line song to 1-2 HTTP requests total (avoids HTTP 429).
        const int chunkSize = 65;
        for (int offset = 0; offset < onlineIndices.Count; offset += chunkSize)
        {
            if (cancellationToken.IsCancellationRequested || IsGoogleRateLimited)
                break;

            int count = Math.Min(chunkSize, onlineIndices.Count - offset);
            List<int> chunk = onlineIndices.GetRange(offset, count);

            StringBuilder sb = new();
            for (int j = 0; j < chunk.Count; j++)
            {
                if (j > 0) sb.Append('\n');
                sb.Append("[[").Append(j).Append("]] ").Append(lines[chunk[j]].Text.Trim());
            }

            try
            {
                (string? rawRoman, string? rawTrans, string? detectedLang) =
                    await RequestOnlineCombinedAsync(sb.ToString(), includeTranslation, targetLanguage, cancellationToken);

                if (!string.IsNullOrWhiteSpace(rawRoman))
                {
                    MatchCollection matches = MarkerRegex.Matches(rawRoman);
                    for (int m = 0; m < matches.Count; m++)
                    {
                        if (!int.TryParse(matches[m].Groups[1].Value, out int localIdx) ||
                            localIdx < 0 || localIdx >= chunk.Count)
                        {
                            continue;
                        }

                        int start = matches[m].Index + matches[m].Length;
                        int end = m + 1 < matches.Count ? matches[m + 1].Index : rawRoman.Length;
                        string segment = CleanOnlineRomanization(rawRoman.Substring(start, end - start));

                        LyricLine targetLine = lines[chunk[localIdx]];
                        if (string.IsNullOrWhiteSpace(targetLine.RomanizedText) &&
                            NeedsOnlineRomanization(targetLine.Text) &&
                            !string.IsNullOrWhiteSpace(segment) &&
                            !string.Equals(segment, targetLine.Text.Trim(), StringComparison.OrdinalIgnoreCase) &&
                            !ContainsUnresolvedCjk(segment))
                        {
                            targetLine.RomanizedText = segment;
                            CacheSet(RomanCache, targetLine.Text.Trim(), segment);
                        }
                    }
                }

                if (includeTranslation &&
                    !string.IsNullOrWhiteSpace(rawTrans) &&
                    !string.Equals(detectedLang, targetLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    MatchCollection matches = MarkerRegex.Matches(rawTrans);
                    for (int m = 0; m < matches.Count; m++)
                    {
                        if (!int.TryParse(matches[m].Groups[1].Value, out int localIdx) ||
                            localIdx < 0 || localIdx >= chunk.Count)
                        {
                            continue;
                        }

                        int start = matches[m].Index + matches[m].Length;
                        int end = m + 1 < matches.Count ? matches[m + 1].Index : rawTrans.Length;
                        string segment = Regex.Replace(
                            rawTrans.Substring(start, end - start).Replace("\r", " ").Replace("\n", " "),
                            @"\s{2,}",
                            " ").Trim();

                        LyricLine targetLine = lines[chunk[localIdx]];
                        if (string.IsNullOrWhiteSpace(targetLine.TranslatedText) &&
                            !string.IsNullOrWhiteSpace(segment) &&
                            !string.Equals(segment, targetLine.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            targetLine.TranslatedText = segment;
                            CacheSet(TranslationCache, $"{targetLanguage}|{targetLine.Text.Trim()}", segment);
                        }
                    }
                }
            }
            catch (Exception ex) when (
                ex is HttpRequestException ||
                ex is OperationCanceledException ||
                ex is JsonException)
            {
                // Keep app responsive on transient errors
            }
        }
    }

    private static async Task<(string? Roman, string? Translation, string? DetectedLang)> RequestOnlineCombinedAsync(
        string text,
        bool includeTranslation,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        List<KeyValuePair<string, string>> formFields = new()
        {
            new KeyValuePair<string, string>("client", "gtx"),
            new KeyValuePair<string, string>("sl", "auto"),
            new KeyValuePair<string, string>("tl", includeTranslation ? targetLanguage : "en"),
            new KeyValuePair<string, string>("dt", "rm"),
            new KeyValuePair<string, string>("q", text)
        };
        if (includeTranslation)
            formFields.Add(new KeyValuePair<string, string>("dt", "t"));

        using FormUrlEncodedContent content = new(formFields);
        using HttpResponseMessage response = await Http.PostAsync(
            "https://translate.googleapis.com/translate_a/single",
            content,
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            MarkGoogleRateLimited();
            return (null, null, null);
        }

        if (!response.IsSuccessStatusCode)
            return (null, null, null);

        string json = await response.Content.ReadAsStringAsync(cancellationToken);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            return (null, null, null);

        string? detectedLang = root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String
            ? root[2].GetString()
            : null;

        JsonElement sentences = root[0];
        if (sentences.ValueKind != JsonValueKind.Array)
            return (null, null, detectedLang);

        StringBuilder romanBuilder = new();
        StringBuilder transBuilder = new();

        foreach (JsonElement sentence in sentences.EnumerateArray())
        {
            if (sentence.ValueKind != JsonValueKind.Array)
                continue;

            if (includeTranslation && sentence.GetArrayLength() > 0 && sentence[0].ValueKind == JsonValueKind.String)
            {
                transBuilder.Append(sentence[0].GetString());
            }

            if (sentence.GetArrayLength() >= 4 && sentence[3].ValueKind == JsonValueKind.String)
            {
                string? part = sentence[3].GetString();
                if (!string.IsNullOrEmpty(part))
                {
                    if (romanBuilder.Length > 0) romanBuilder.Append(' ');
                    romanBuilder.Append(part);
                }
            }
        }

        return (
            romanBuilder.Length > 0 ? romanBuilder.ToString() : null,
            transBuilder.Length > 0 ? transBuilder.ToString() : null,
            detectedLang
        );
    }

    private static string CleanOnlineRomanization(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";

        string cleaned = value
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();

        cleaned = TildeElongationRegex.Replace(cleaned, "$1$2");
        cleaned = cleaned
            .Replace("ā", "aa").Replace("Ā", "Aa")
            .Replace("ē", "ee").Replace("Ē", "Ee")
            .Replace("ī", "ii").Replace("Ī", "Ii")
            .Replace("ō", "oo").Replace("Ō", "Oo")
            .Replace("ū", "uu").Replace("Ū", "Uu");

        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
        return cleaned;
    }

    private static bool ContainsUnresolvedCjk(string text)
    {
        foreach (char c in text)
        {
            if (IsCjk(c) || IsKana(c) || IsHangulSyllable(c))
                return true;
        }

        return false;
    }

    public static string? Romanize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) ||
            !ContainsTransliterableScript(text) ||
            NeedsOnlineRomanization(text))
            return null;

        StringBuilder sb = new(text.Length * 2);
        bool geminateNext = false;
        bool changed = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (c is 'っ' or 'ッ')
            {
                geminateNext = true;
                changed = true;
                continue;
            }

            if (c == 'ー')
            {
                if (sb.Length > 0)
                {
                    char last = char.ToLowerInvariant(sb[^1]);
                    if (last is 'a' or 'e' or 'i' or 'o' or 'u')
                        sb.Append(last);
                }
                changed = true;
                continue;
            }

            if (i + 1 < text.Length)
            {
                string pair = text.Substring(i, 2);
                if (KanaDigraphs.TryGetValue(pair, out string? digraph))
                {
                    AppendWithGemination(sb, digraph, ref geminateNext);
                    i++;
                    changed = true;
                    continue;
                }
            }

            if (KanaMap.TryGetValue(c, out string? kana))
            {
                AppendWithGemination(sb, kana, ref geminateNext);
                changed = true;
                continue;
            }

            if (IsHangulSyllable(c))
            {
                int index = c - 0xAC00;
                int initial = index / 588;
                int medial = (index % 588) / 28;
                int final = index % 28;

                sb.Append(HangulInitials[initial]);
                sb.Append(HangulMedials[medial]);
                sb.Append(HangulFinals[final]);
                changed = true;
                geminateNext = false;
                continue;
            }

            char lower = char.ToLowerInvariant(c);
            if (CyrillicMap.TryGetValue(lower, out string? cyr))
            {
                sb.Append(char.IsUpper(c) ? Capitalize(cyr) : cyr);
                changed = true;
                geminateNext = false;
                continue;
            }

            if (GreekMap.TryGetValue(lower, out string? grk))
            {
                sb.Append(char.IsUpper(c) ? Capitalize(grk) : grk);
                changed = true;
                geminateNext = false;
                continue;
            }

            sb.Append(c);
            geminateNext = false;
        }

        if (!changed)
            return null;

        string result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ||
               string.Equals(result, text.Trim(), StringComparison.Ordinal)
            ? null
            : result;
    }

    private static void AppendWithGemination(StringBuilder sb, string romaji, ref bool geminateNext)
    {
        if (geminateNext && romaji.Length > 0 && "kgstzdbpfcj".Contains(romaji[0]))
        {
            sb.Append(romaji.StartsWith("ch", StringComparison.Ordinal) ? 't' : romaji[0]);
        }

        sb.Append(romaji);
        geminateNext = false;
    }

    private static string Capitalize(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        return value.Length == 1
            ? char.ToUpperInvariant(value[0]).ToString()
            : char.ToUpperInvariant(value[0]) + value[1..];
    }

    private static string? RomanizeChineseOffline(string text)
    {
        try
        {
            List<string> tokens = PinyinConverter.ConvertToPinyin(text, withTone: false).ToList();
            if (tokens.Count == 0)
                return null;

            string joined = string.Join(" ", tokens.Where(t => !string.IsNullOrWhiteSpace(t)));
            joined = Regex.Replace(joined, @"\s{2,}", " ").Trim();
            if (string.IsNullOrWhiteSpace(joined) ||
                string.Equals(joined, text.Trim(), StringComparison.OrdinalIgnoreCase) ||
                ContainsUnresolvedCjk(joined))
            {
                return null;
            }

            return joined;
        }
        catch
        {
            return null;
        }
    }

    private static bool ContainsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        foreach (char c in text)
        {
            if (IsCjk(c))
                return true;
        }

        return false;
    }

    private static bool ContainsKana(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        foreach (char c in text)
        {
            if (IsKana(c))
                return true;
        }

        return false;
    }

    private static bool IsCjk(char c) => c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF');

    private static bool IsHangulSyllable(char c) => c is >= '\uAC00' and <= '\uD7A3';

    private static bool IsKana(char c) => c is >= '\u3040' and <= '\u30FF';

    private static bool IsCyrillic(char c) => c is >= '\u0400' and <= '\u04FF';

    private static bool IsGreek(char c) => c is >= '\u0370' and <= '\u03FF';

    private static bool IsThai(char c) => c is >= '\u0E00' and <= '\u0E7F';

    private static bool IsArabic(char c) => c is >= '\u0600' and <= '\u06FF';

    private static bool IsDevanagari(char c) => c is >= '\u0900' and <= '\u097F';

    private static bool IsHebrew(char c) => c is >= '\u0590' and <= '\u05FF';
}
