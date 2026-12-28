using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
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
    const string DefaultVersion = "v1.0.0-rc3";
    const string RepoSlug = "hrdcoreee/X360Gram";
    const string StagingDirName = "_upd";
    const string OldDirName = "_old";
    const string TempZipName = "upd.zip";
    const string WriteProbeName = "u_chk.tmp";
    static int tempSeq;

    public static string CurrentVersion => GetCurrentVersion();

    public static string GetCurrentVersion()
    {
        try
        {
            string? info = typeof(UpdateChecker).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;

            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                if (plus >= 0)
                    info = info[..plus];
                info = info.Trim();

                if (!string.IsNullOrEmpty(info) && !string.Equals(info, "1.0.0", StringComparison.Ordinal))
                    return info.StartsWith('v') || info.StartsWith('V') ? "v" + info[1..] : "v" + info;
            }
        }
        catch { }

        return DefaultVersion;
    }

    public static bool CanWriteAppDirectory(out string error)
    {
        string probePath = Path.Combine(AppContext.BaseDirectory, WriteProbeName);
        try
        {
            using (var fs = new FileStream(probePath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 16))
            {
                fs.WriteByte(0);
            }
            File.Delete(probePath);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(probePath)) File.Delete(probePath); } catch { }
            error = Loc.T(
                $"Папка приложения доступна только для чтения: {ex.Message}",
                $"Application folder is read-only: {ex.Message}");
            return false;
        }
    }

    public static void CleanupOldUpdateFiles()
    {
        string baseDir = AppContext.BaseDirectory;
        TryDeleteDirectory(Path.Combine(baseDir, OldDirName));
        TryDeleteDirectory(Path.Combine(baseDir, StagingDirName));
        TryDeleteFile(Path.Combine(baseDir, TempZipName));
        TryDeleteFile(Path.Combine(baseDir, WriteProbeName));
        CleanupFallbackOldFiles(baseDir);
    }

    static void CleanupFallbackOldFiles(string dir)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "_u*.old", SearchOption.TopDirectoryOnly))
                TryDeleteFile(file);

            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                string name = Path.GetFileName(sub);
                if (name.Equals("cache", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("data", StringComparison.OrdinalIgnoreCase))
                    continue;
                CleanupFallbackOldFiles(sub);
            }
        }
        catch { }
    }

    static void TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
        catch { }
    }

    static void TryDeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return;

            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                TryDeleteFile(file);

            Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    static bool IsProtectedUserPath(string relPath, string baseDir)
    {
        string normalized = relPath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrEmpty(normalized))
            return true;

        int slash = normalized.IndexOf('/');
        string topSegment = slash >= 0 ? normalized[..slash] : normalized;
        if (topSegment.Equals("cache", StringComparison.OrdinalIgnoreCase)
            || topSegment.Equals("data", StringComparison.OrdinalIgnoreCase)
            || topSegment.Equals(OldDirName, StringComparison.OrdinalIgnoreCase)
            || topSegment.Equals(StagingDirName, StringComparison.OrdinalIgnoreCase))
            return true;

        string fileName = Path.GetFileName(normalized);
        if (string.IsNullOrEmpty(fileName))
            return true;

        if (normalized.Equals("telegram.json", StringComparison.OrdinalIgnoreCase))
            return File.Exists(Path.Combine(baseDir, "telegram.json"));

        if (fileName.StartsWith("WTelegram.session", StringComparison.OrdinalIgnoreCase))
            return true;

        if (fileName.Equals("default.log", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals(TempZipName, StringComparison.OrdinalIgnoreCase)
            || fileName.Equals(WriteProbeName, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public static bool IsInstallableAsset(string assetName) =>
        !string.IsNullOrWhiteSpace(assetName)
        && (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            || assetName.EndsWith(".xex", StringComparison.OrdinalIgnoreCase));

    public static async Task<(bool Success, string Error)> InstallReleaseInPlaceAsync(
        string assetUrl,
        string assetName,
        TelegramConfig config,
        Action<string>? onStage = null,
        Action<long, long>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!CanWriteAppDirectory(out string writeErr))
            return (false, writeErr);

        string baseDir = AppContext.BaseDirectory;
        string zipPath = Path.Combine(baseDir, TempZipName);
        string stagingDir = Path.Combine(baseDir, StagingDirName);
        string oldDir = Path.Combine(baseDir, OldDirName);

        TryDeleteDirectory(stagingDir);
        TryDeleteFile(zipPath);

        try
        {
            // Phase 2: Stream download into upd.zip
            onStage?.Invoke(Loc.T("Загрузка обновления...", "Downloading update..."));
            using (HttpClient http = CreateHttpClient(config))
            {
                http.Timeout = TimeSpan.FromMinutes(10);
                using HttpResponseMessage resp = await http.GetAsync(
                    assetUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return (false, $"HTTP {(int)resp.StatusCode}");

                long total = resp.Content.Headers.ContentLength ?? 0;
                long received = 0;
                var buffer = new byte[4096];

                using Stream netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096);
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    onProgress?.Invoke(received, total);
                }
            }

            // Phase 3: Validate & extract into _upd/
            onStage?.Invoke(Loc.T("Распаковка файлов...", "Extracting files..."));
            Directory.CreateDirectory(stagingDir);

            if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ExtractZipToStaging(zipPath, stagingDir, baseDir, ct);
            }
            else if (assetName.EndsWith(".xex", StringComparison.OrdinalIgnoreCase))
            {
                File.Move(zipPath, Path.Combine(stagingDir, "default.xex"), overwrite: true);
            }
            else
            {
                TryDeleteFile(zipPath);
                TryDeleteDirectory(stagingDir);
                return (false, Loc.T("Неподдерживаемый формат файла обновления.", "Unsupported update package format."));
            }

            bool hasBinary = File.Exists(Path.Combine(stagingDir, "default.xex"))
                || File.Exists(Path.Combine(stagingDir, "X360Gram.dll"));
            if (!hasBinary)
            {
                TryDeleteFile(zipPath);
                TryDeleteDirectory(stagingDir);
                return (false, Loc.T(
                    "В архиве не найдены default.xex или X360Gram.dll.",
                    "Archive does not contain default.xex or X360Gram.dll."));
            }

            // Phase 4: Safe in-place swap with locked-file rename & rollback
            onStage?.Invoke(Loc.T("Замена файлов...", "Replacing files..."));
            Directory.CreateDirectory(oldDir);

            string stagingFull = Path.GetFullPath(stagingDir);
            if (!stagingFull.EndsWith(Path.DirectorySeparatorChar))
                stagingFull += Path.DirectorySeparatorChar;

            var swapped = new List<(string LivePath, string? BackupPath)>();
            int seq = 0;

            try
            {
                foreach (string stagedFile in Directory.EnumerateFiles(stagingDir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();

                    string stagedFull = Path.GetFullPath(stagedFile);
                    string relPath = Path.GetRelativePath(stagingFull, stagedFull);
                    if (IsProtectedUserPath(relPath, baseDir))
                        continue;

                    string livePath = Path.Combine(baseDir, relPath);
                    string? liveDir = Path.GetDirectoryName(livePath);
                    if (!string.IsNullOrEmpty(liveDir))
                        Directory.CreateDirectory(liveDir);

                    string? backupPath = null;
                    if (File.Exists(livePath))
                    {
                        ClearReadOnly(livePath);
                        seq++;
                        string candidateOld = Path.Combine(oldDir, $"o{seq:x}.old");
                        try
                        {
                            File.Move(livePath, candidateOld);
                            backupPath = candidateOld;
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            string sameDirOld = Path.Combine(liveDir ?? baseDir, $"_u{seq:x}.old");
                            File.Move(livePath, sameDirOld);
                            backupPath = sameDirOld;
                        }
                    }

                    try
                    {
                        File.Move(stagedFile, livePath);
                        swapped.Add((livePath, backupPath));
                    }
                    catch
                    {
                        if (backupPath is not null && File.Exists(backupPath) && !File.Exists(livePath))
                        {
                            try { File.Move(backupPath, livePath); } catch { }
                        }
                        throw;
                    }
                }
            }
            catch (Exception swapEx)
            {
                for (int i = swapped.Count - 1; i >= 0; i--)
                {
                    var (livePath, backupPath) = swapped[i];
                    try
                    {
                        if (File.Exists(livePath))
                        {
                            string rollbackTarget = Path.Combine(stagingDir, $"_rb{i:x}");
                            try { File.Move(livePath, rollbackTarget); }
                            catch { TryDeleteFile(livePath); }
                        }
                        if (backupPath is not null && File.Exists(backupPath))
                            File.Move(backupPath, livePath);
                    }
                    catch { }
                }

                TryDeleteFile(zipPath);
                TryDeleteDirectory(stagingDir);
                return (false, swapEx.Message);
            }

            // Phase 5: Cleanup staging (_old/ stays until next boot)
            TryDeleteFile(zipPath);
            TryDeleteDirectory(stagingDir);
            return (true, "");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(zipPath);
            TryDeleteDirectory(stagingDir);
            return (false, Loc.T("Обновление отменено.", "Update cancelled."));
        }
        catch (Exception ex)
        {
            TryDeleteFile(zipPath);
            TryDeleteDirectory(stagingDir);
            return (false, ex.Message);
        }
    }

    static void ExtractZipToStaging(string zipPath, string stagingDir, string baseDir, CancellationToken ct)
    {
        string stagingFull = Path.GetFullPath(stagingDir);
        if (!stagingFull.EndsWith(Path.DirectorySeparatorChar))
            stagingFull += Path.DirectorySeparatorChar;

        using var zipFs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096);
        using var archive = new ZipArchive(zipFs, ZipArchiveMode.Read);

        var fileEntries = new List<(ZipArchiveEntry Entry, string NormPath)>();
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)
                || entry.FullName.EndsWith('/')
                || entry.FullName.EndsWith('\\'))
                continue;

            string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (!string.IsNullOrEmpty(norm))
                fileEntries.Add((entry, norm));
        }

        string commonPrefix = "";
        if (fileEntries.Count > 0)
        {
            int firstSlash = fileEntries[0].NormPath.IndexOf('/');
            if (firstSlash > 0)
            {
                string candidate = fileEntries[0].NormPath[..(firstSlash + 1)];
                bool allShare = true;
                for (int i = 1; i < fileEntries.Count; i++)
                {
                    if (!fileEntries[i].NormPath.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        allShare = false;
                        break;
                    }
                }
                if (allShare)
                    commonPrefix = candidate;
            }
        }

        var buffer = new byte[4096];
        foreach (var (entry, normPath) in fileEntries)
        {
            ct.ThrowIfCancellationRequested();

            string relPath = commonPrefix.Length > 0 ? normPath[commonPrefix.Length..] : normPath;
            if (string.IsNullOrWhiteSpace(relPath) || IsProtectedUserPath(relPath, baseDir))
                continue;

            string destPath = Path.GetFullPath(Path.Combine(stagingDir, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe path in archive: {relPath}");

            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            using Stream entryStream = entry.Open();
            using var outFs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096);
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                outFs.Write(buffer, 0, read);
        }
    }

    static void ClearReadOnly(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch { }
    }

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
