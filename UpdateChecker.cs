using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace X360Gram;

sealed class GitHubReleaseInfo
{
    public string TagName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string AssetUrl { get; set; } = "";
    public long AssetSize { get; set; }
    public bool IsNewer { get; set; }
}

static class UpdateChecker
{
    public const string CurrentVersion = "v1.0.0-rc3";
    const string RepoSlug = "hrdcoreee/X360Gram";
    static int tempSeq;

    static HttpClient CreateHttpClient(TelegramConfig config)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        };

        if (config.ProxyEnabled == true && !string.IsNullOrWhiteSpace(config.ProxyUrl))
        {
            string rawProxy = config.ProxyUrl.Trim();
            if (!rawProxy.Contains("://"))
                rawProxy = "socks5://" + rawProxy;
            if (Uri.TryCreate(rawProxy, UriKind.Absolute, out Uri? proxyUri))
            {
                var webProxy = new WebProxy(proxyUri);
                if (!string.IsNullOrWhiteSpace(config.ProxyUser))
                    webProxy.Credentials = new NetworkCredential(config.ProxyUser, config.ProxyPass ?? "");
                handler.Proxy = webProxy;
                handler.UseProxy = true;
            }
        }

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("X360Gram/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<(GitHubReleaseInfo? Release, string Error)> CheckLatestReleaseAsync(
        TelegramConfig config,
        CancellationToken ct = default)
    {
        using HttpClient http = CreateHttpClient(config);
        try
        {
            using HttpResponseMessage latestResp = await http.GetAsync(
                $"https://api.github.com/repos/{RepoSlug}/releases/latest",
                ct).ConfigureAwait(false);

            string json;
            if (latestResp.StatusCode == HttpStatusCode.NotFound)
            {
                using HttpResponseMessage listResp = await http.GetAsync(
                    $"https://api.github.com/repos/{RepoSlug}/releases?per_page=1",
                    ct).ConfigureAwait(false);
                if (!listResp.IsSuccessStatusCode)
                    return (null, $"HTTP {(int)listResp.StatusCode}");

                json = await listResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using JsonDocument arrDoc = JsonDocument.Parse(json);
                if (arrDoc.RootElement.ValueKind != JsonValueKind.Array || arrDoc.RootElement.GetArrayLength() == 0)
                    return (null, Loc.T("Релизы не найдены.", "No releases found."));

                return (ParseRelease(arrDoc.RootElement[0]), "");
            }

            if (!latestResp.IsSuccessStatusCode)
                return (null, $"HTTP {(int)latestResp.StatusCode}");

            json = await latestResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            return (ParseRelease(doc.RootElement), "");
        }
        catch (OperationCanceledException)
        {
            return (null, Loc.T("Таймаут запроса.", "Request timed out."));
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    static GitHubReleaseInfo ParseRelease(JsonElement root)
    {
        string tag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() ?? "" : "";
        string name = root.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? "" : "";
        string body = root.TryGetProperty("body", out JsonElement bodyEl) ? bodyEl.GetString() ?? "" : "";

        string bestName = "";
        string bestUrl = "";
        long bestSize = 0;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string aName = asset.TryGetProperty("name", out JsonElement an) ? an.GetString() ?? "" : "";
                string aUrl = asset.TryGetProperty("browser_download_url", out JsonElement au) ? au.GetString() ?? "" : "";
                long aSize = asset.TryGetProperty("size", out JsonElement asz) ? asz.GetInt64() : 0;
                if (string.IsNullOrEmpty(aUrl))
                    continue;

                bool isPreferred = aName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    || aName.EndsWith(".xex", StringComparison.OrdinalIgnoreCase);
                if (string.IsNullOrEmpty(bestUrl) || isPreferred)
                {
                    bestName = aName;
                    bestUrl = aUrl;
                    bestSize = aSize;
                    if (isPreferred)
                        break;
                }
            }
        }

        return new GitHubReleaseInfo
        {
            TagName = tag,
            Name = string.IsNullOrWhiteSpace(name) ? tag : name,
            Body = body.Trim(),
            AssetName = bestName,
            AssetUrl = bestUrl,
            AssetSize = bestSize,
            IsNewer = IsVersionNewer(tag, CurrentVersion),
        };
    }

    public static async Task<(string? SavedPath, string Error)> DownloadAssetAsync(
        string url,
        string destDir,
        string fileName,
        TelegramConfig config,
        Action<long, long>? onProgress = null,
        CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(destDir);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }

        string safeName = FileBrowserOverlay.SanitizeFatxFileName(fileName, "update", Path.GetExtension(fileName));
        string finalPath = FileBrowserOverlay.EnsureUniquePath(destDir, safeName);
        string tmpPath = Path.Combine(destDir, $"u{(uint)Interlocked.Increment(ref tempSeq):x}.tmp");

        try
        {
            using HttpClient http = CreateHttpClient(config);
            http.Timeout = TimeSpan.FromMinutes(10);
            using HttpResponseMessage resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (null, $"HTTP {(int)resp.StatusCode}");

            long total = resp.Content.Headers.ContentLength ?? 0;
            long received = 0;
            var buffer = new byte[4096];

            using (Stream netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
            {
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    onProgress?.Invoke(received, total);
                }
            }

            if (File.Exists(finalPath))
                File.Delete(finalPath);
            File.Move(tmpPath, finalPath);
            return (finalPath, "");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            return (null, ex.Message);
        }
    }

    public static bool IsVersionNewer(string latestTag, string currentTag)
    {
        var (lCore, lPre, lPreNum) = ParseVersion(latestTag);
        var (cCore, cPre, cPreNum) = ParseVersion(currentTag);

        for (int i = 0; i < 3; i++)
        {
            if (lCore[i] != cCore[i])
                return lCore[i] > cCore[i];
        }

        if (lPre == cPre)
            return lPreNum > cPreNum;

        return lPre > cPre;
    }

    static (int[] Core, int PreRank, int PreNum) ParseVersion(string raw)
    {
        string s = (raw ?? "").Trim().TrimStart('v', 'V');
        string corePart = s;
        string prePart = "";
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            corePart = s[..dash];
            prePart = s[(dash + 1)..].ToLowerInvariant();
        }

        int[] core = new int[3];
        string[] segs = corePart.Split('.');
        for (int i = 0; i < 3 && i < segs.Length; i++)
            int.TryParse(segs[i], out core[i]);

        int preRank = 3; // stable
        int preNum = 0;
        if (!string.IsNullOrEmpty(prePart))
        {
            if (prePart.StartsWith("alpha")) preRank = 0;
            else if (prePart.StartsWith("beta")) preRank = 1;
            else if (prePart.StartsWith("rc")) preRank = 2;
            else preRank = 1;

            int numStart = 0;
            while (numStart < prePart.Length && !char.IsDigit(prePart[numStart]))
                numStart++;
            if (numStart < prePart.Length)
                int.TryParse(prePart[numStart..], out preNum);
        }

        return (core, preRank, preNum);
    }
}
