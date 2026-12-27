using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.YouTube.Configuration;
using Jellyfin.Plugin.YouTube.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YouTube.Api;

public partial class YouTubeApiClient
{
    public static string ResolveYtDlpBinary(PluginConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.YtDlpPath) && File.Exists(config.YtDlpPath))
        {
            return config.YtDlpPath;
        }

        if (config.AutoDetectYtDlp)
        {
            var candidates = new[]
            {
                "/config/bin/yt-dlp",
                "/usr/local/bin/yt-dlp",
                "/usr/bin/yt-dlp",
                "C:\\yt-dlp\\yt-dlp.exe",
                "yt-dlp"
            };

            foreach (var cand in candidates)
            {
                if (cand != "yt-dlp" && File.Exists(cand))
                {
                    return cand;
                }
            }
        }

        return !string.IsNullOrWhiteSpace(config.YtDlpPath) ? config.YtDlpPath : "yt-dlp";
    }

    private static bool IsM3u8Url(string url) =>
        url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("hls_playlist", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("hls_variant", StringComparison.OrdinalIgnoreCase);

    private static int _activeYtDlpProcesses;

    private static async Task<string?> RunYtDlpJsonAsync(
        string ytDlpBin,
        string videoId,
        PluginConfiguration config,
        bool useProxy)
    {
        var args = new List<string>
        {
            "--no-warnings",
            "--no-playlist",
            "--geo-bypass",
            "--geo-bypass-country",
            !string.IsNullOrWhiteSpace(config.PreferredRegion) ? config.PreferredRegion : "DE",
            "--socket-timeout",
            "5",
            "--extractor-args",
            "youtube:player_client=visionos,tv",
            "--compat-options",
            "no-youtube-unavailable-videos",
            "--no-write-auto-subs",
            "--no-write-subs",
            "--skip-download",
            "-J"
        };

        var denoPath = File.Exists("/usr/local/bin/deno")
            ? "/usr/local/bin/deno"
            : (File.Exists("/config/bin/deno") ? "/config/bin/deno" : null);
        if (denoPath != null)
        {
            args.Add("--js-runtimes");
            args.Add($"deno:{denoPath}");
        }

        if (useProxy && !string.IsNullOrWhiteSpace(config.ProxyUrl))
        {
            args.Add("--proxy");
            args.Add(config.ProxyUrl);
        }

        if (!string.IsNullOrWhiteSpace(config.CookiesText))
        {
            var cookieFile = "/tmp/yt_jellyfin_cookies.txt";
            await File.WriteAllTextAsync(cookieFile, config.CookiesText).ConfigureAwait(false);
            args.Add("--cookies");
            args.Add(cookieFile);
        }

        args.Add($"https://www.youtube.com/watch?v={videoId}");

        var psi = new ProcessStartInfo
        {
            FileName = ytDlpBin,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        var maxConcurrent = Math.Clamp(config.MaxConcurrentYtDlpProcesses > 0 ? config.MaxConcurrentYtDlpProcesses : 4, 1, 16);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var current = Volatile.Read(ref _activeYtDlpProcesses);
            if (current < maxConcurrent && Interlocked.CompareExchange(ref _activeYtDlpProcesses, current + 1, current) == current)
            {
                break;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }

            await Task.Delay(100).ConfigureAwait(false);
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return null;
            }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            try
            {
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return null;
            }

            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);

            return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout) ? stdout : null;
        }
        finally
        {
            Interlocked.Decrement(ref _activeYtDlpProcesses);
        }
    }

    private static void ParseSubtitlesAndCaptions(JsonElement root, YouTubeStreamInfoDto info)
    {
        var subtitleTrackMap = new Dictionary<string, YouTubeSubtitleTrackDto>(StringComparer.OrdinalIgnoreCase);
        var config = Plugin.Instance?.Configuration;
        var prefLang = (config?.PreferredLanguage ?? "de").Split('-')[0];

        // 1. Official/Manual Subtitles — always include all
        var manualLangs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("subtitles", out var subs) && subs.ValueKind == JsonValueKind.Object)
        {
            foreach (var langProp in subs.EnumerateObject())
            {
                if (langProp.Value.ValueKind != JsonValueKind.Array) continue;
                // Skip internal yt metadata keys
                if (langProp.Name.Equals("live_chat", StringComparison.OrdinalIgnoreCase)) continue;

                foreach (var entry in langProp.Value.EnumerateArray())
                {
                    var ext = entry.TryGetProperty("ext", out var eProp) ? eProp.GetString() : null;
                    var url = entry.TryGetProperty("url", out var uProp) ? uProp.GetString() : null;
                    var name = entry.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;

                    if (!string.IsNullOrWhiteSpace(url) && (ext == "vtt" || ext == "ttml" || ext == "srv3" || ext == "srv1"))
                    {
                        var langCode = langProp.Name;
                        var baseLang = langCode.Split('-')[0];
                        var title = !string.IsNullOrWhiteSpace(name) ? name : langCode;
                        var isDefault = baseLang.Equals(prefLang, StringComparison.OrdinalIgnoreCase) ||
                                        baseLang.Equals("en", StringComparison.OrdinalIgnoreCase);
                        info.Subtitles[langCode] = url;
                        manualLangs.Add(langCode);
                        manualLangs.Add(baseLang);
                        subtitleTrackMap[langCode] = new YouTubeSubtitleTrackDto
                        {
                            Language = langCode,
                            Title = title,
                            Format = "vtt",
                            IsAutoGenerated = false,
                            IsDefault = isDefault,
                            StreamUrl = url
                        };
                        break;
                    }
                }
            }
        }

        // 2. Auto-Generated Captions — ONLY for the video's native language & preferred language.
        // YouTube auto-generates captions in the native language and also offers auto-TRANSLATIONS
        // into 100+ languages. We detect native auto-captions vs. translations:
        // - Native: langCode matches info.NativeLanguage or is the only non-prefixed code
        // - Translation: entries in automatic_captions that are NOT the native language are translations
        // Rule: include only native-language auto-captions + preferred-language auto-captions (if available).
        // This matches SmartTube behaviour: shows the actual subtitle options, not 100+ translation stubs.
        if (root.TryGetProperty("automatic_captions", out var autoSubs) && autoSubs.ValueKind == JsonValueKind.Object)
        {
            var nativeLang = info.NativeLanguage?.Split('-')[0] ?? string.Empty;

            // Build set of languages to include from auto-captions
            var allowedAutoCaptionLangs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Always allow native language
            if (!string.IsNullOrWhiteSpace(nativeLang))
            {
                allowedAutoCaptionLangs.Add(nativeLang);
            }

            // Allow preferred language
            allowedAutoCaptionLangs.Add(prefLang);
            allowedAutoCaptionLangs.Add("de");
            allowedAutoCaptionLangs.Add("en");

            // Also scan for any lang codes in auto_captions that DON'T have a "-orig" suffix
            // and appear to be real captions (not machine translations of other languages).
            // Key insight: yt-dlp marks translated auto-captions with the source lang in the URL
            // e.g. tlang=fr means it's a translated caption. We detect these by checking if
            // the URL contains "tlang=" which indicates it's a translation endpoint.
            foreach (var langProp in autoSubs.EnumerateObject())
            {
                var langCode = langProp.Name;
                var baseLang = langCode.Split('-')[0];
                if (subtitleTrackMap.ContainsKey(langCode)) continue;
                if (langProp.Value.ValueKind != JsonValueKind.Array) continue;

                // Check if this is a native auto-caption or a translation
                var isAllowed = allowedAutoCaptionLangs.Contains(baseLang) || allowedAutoCaptionLangs.Contains(langCode);
                if (!isAllowed) continue;

                foreach (var entry in langProp.Value.EnumerateArray())
                {
                    var ext = entry.TryGetProperty("ext", out var eProp) ? eProp.GetString() : null;
                    var url = entry.TryGetProperty("url", out var uProp) ? uProp.GetString() : null;
                    var name = entry.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;

                    if (!string.IsNullOrWhiteSpace(url) && (ext == "vtt" || ext == "ttml" || ext == "srv3" || ext == "srv1"))
                    {
                        // Skip if it's a translated caption (URL contains tlang= pointing to another language)
                        var isTranslation = !string.IsNullOrWhiteSpace(nativeLang) &&
                                            url.Contains("tlang=", StringComparison.OrdinalIgnoreCase) &&
                                            !url.Contains($"tlang={Uri.EscapeDataString(baseLang)}", StringComparison.OrdinalIgnoreCase) &&
                                            !url.Contains($"tlang={baseLang}", StringComparison.OrdinalIgnoreCase);
                        if (isTranslation) continue;

                        var title = !string.IsNullOrWhiteSpace(name) ? $"{name} (Auto)" : $"{langCode} (Auto)";
                        if (!info.Subtitles.ContainsKey(langCode)) info.Subtitles[langCode] = url;
                        subtitleTrackMap[langCode] = new YouTubeSubtitleTrackDto { Language = langCode, Title = title, Format = "vtt", IsAutoGenerated = true, IsDefault = false, StreamUrl = url };
                        break;
                    }
                }
            }
        }

        info.SubtitleTracks = subtitleTrackMap.Values
            .OrderBy(s => s.IsAutoGenerated)
            .ThenByDescending(s => s.IsDefault)
            .ThenBy(s => s.Language)
            .ToList();
    }
}
