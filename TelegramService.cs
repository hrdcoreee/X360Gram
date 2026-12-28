using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TL;
using WTelegram;

namespace X360Gram;

enum LoginState
{
    NotConfigured,
    Connecting,
    NeedCode,
    NeedPassword,
    Connected,
    Error,
}

enum SyncPhase
{
    Idle,
    Connecting,
    Updating,
    Connected,
    Offline,
}

sealed class TelegramService : IDisposable
{
    const long MaxDownloadBytes = 15L * 1024 * 1024;
    const long MaxSaveDownloadBytes = 512L * 1024 * 1024;
    const long MaxUploadBytes = 512L * 1024 * 1024;
    const int MaxCachedEntities = 350;
    const int MaxCachedMediaHandles = 150;
    const int MaxDiskCachedChats = 15;
    const int MaxDiskCachedMessagesPerChat = 25;

    static readonly string[] AvatarColors =
    {
        "#2E7D32", "#107C10", "#1E88E5", "#8E24AA", "#E65100", "#00838F", "#C62828",
    };

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    static readonly object FileWriteLock = new();
    static int tempFileSeq;

    static string MakeShortTempPath(string dir) =>
        Path.Combine(dir, $"t{(uint)Interlocked.Increment(ref tempFileSeq):x}.tmp");

    public TelegramConfig Config { get; private set; }
    public LoginState State { get; private set; } = LoginState.NotConfigured;
    public SyncPhase SyncState { get; private set; } = SyncPhase.Idle;
    public bool IsAuthFailure { get; private set; }
    public bool IsUsingProxy { get; private set; }
    public string ProxyLabel { get; private set; } = "";
    public string LastError { get; private set; } = "";
    public string AccountName { get; private set; } = "";
    public long AccountUserId { get; private set; }
    public string AccountUsername { get; private set; } = "";
    public string AccountPhone { get; private set; } = "";
    public bool AccountHasPhoto { get; private set; }
    public long AccountPhotoId { get; private set; }

    public event Action<long, MessageItem>? IncomingMessage;
    public event Action<long, string>? TypingStatusChanged;
    public event Action<long, string>? UserStatusChanged;
    public event Action<long, int>? OutboxReadUpdated;
    public event Action<SyncPhase>? SyncStateChanged;
    public event Action<string>? ConnectionLost;
    public event Action<long, PollData>? PollUpdated;
    public event Action<long, int, List<ReactionItem>>? MessageReactionsUpdated;
    public event Action<long, bool>? ChatMuteChanged;

    public static (string Emoticon, string DisplayName)[] GetQuickReactions() => new[]
    {
        ("\U0001F44D", "\U0001F44D " + Loc.T("Нравится", "Like")),
        ("\u2764", "\u2764\uFE0F " + Loc.T("Сердце", "Heart")),
        ("\U0001F525", "\U0001F525 " + Loc.T("Огонь", "Fire")),
        ("\U0001F602", "\U0001F602 " + Loc.T("Ха-ха", "Haha")),
        ("\U0001F44F", "\U0001F44F " + Loc.T("Браво", "Clap")),
        ("\U0001F62E", "\U0001F62E " + Loc.T("Шок", "Wow")),
        ("\U0001F622", "\U0001F622 " + Loc.T("Грусть", "Sad")),
        ("\U0001F44E", "\U0001F44E " + Loc.T("Дизлайк", "Dislike")),
    };

    public static string FormatReactionLabel(string emoticon)
    {
        if (string.IsNullOrWhiteSpace(emoticon))
            return "";
        string trimmed = emoticon.Trim();
        return trimmed switch
        {
            "\u2764" => "\u2764\uFE0F",
            "\u26A1" => "\u26A1\uFE0F",
            "\u270C" => "\u270C\uFE0F",
            "\u2B50" => "\u2B50\uFE0F",
            "\u2600" => "\u2600\uFE0F",
            _ => trimmed,
        };
    }

    static List<ReactionItem>? MapReactions(MessageReactions? reactions)
    {
        if (reactions?.results is null || reactions.results.Length == 0)
            return null;

        var list = new List<ReactionItem>();
        foreach (ReactionCount rc in reactions.results)
        {
            if (rc.reaction is not ReactionEmoji re || string.IsNullOrEmpty(re.emoticon) || rc.count <= 0)
                continue;
            list.Add(new ReactionItem
            {
                Emoticon = re.emoticon,
                Label = FormatReactionLabel(re.emoticon),
                Count = rc.count,
                IsChosen = rc.flags.HasFlag(ReactionCount.Flags.has_chosen_order),
            });
        }

        if (list.Count == 0)
            return null;

        list.Sort((a, b) => b.Count.CompareTo(a.Count));
        if (list.Count > 6)
            list.RemoveRange(6, list.Count - 6);
        return list;
    }

    public bool IsClientDisconnected => client is null || client.Disconnected;

    readonly object clientSync = new();
    readonly SemaphoreSlim connectLock = new(1, 1);
    CancellationTokenSource? clientCts;
    Func<IObject, Task>? clientOtherHandler;
    int clientGeneration;

    Client? client;
    bool resumeOnlyMode;
    bool defaultUsersMuted;
    bool defaultChatsMuted;
    bool defaultBroadcastsMuted;
    readonly ConcurrentDictionary<long, InputPeer> peersById = new();
    readonly ConcurrentDictionary<long, IPeerInfo> peerInfosById = new();
    readonly ConcurrentDictionary<long, User> usersById = new();
    readonly ConcurrentDictionary<long, ChatBase> chatsById = new();
    readonly ConcurrentDictionary<long, Photo> messagePhotosById = new();
    readonly ConcurrentDictionary<long, Document> messageDocumentsById = new();
    readonly ConcurrentDictionary<long, Document> pickerDocumentsById = new();
    readonly ConcurrentDictionary<long, byte> noAvatarPeers = new();
    readonly ConcurrentDictionary<long, int> readOutboxMaxByChat = new();
    readonly ConcurrentDictionary<long, (int Members, int Online)> chatMemberCounts = new();
    readonly ConcurrentDictionary<long, (int Id, string Preview, DateTime FetchedUtc)> pinnedByChat = new();
    readonly ConcurrentDictionary<int, DialogFilterBase> dialogFiltersById = new();
    readonly SemaphoreSlim avatarSemaphore = new(1, 1);
    readonly SemaphoreSlim photoSemaphore = new(1, 1);
    readonly SemaphoreSlim docSemaphore = new(1, 1);
    readonly string avatarCacheDir = Path.Combine(AppContext.BaseDirectory, "cache", "avatars");
    readonly string photoCacheDir = Path.Combine(AppContext.BaseDirectory, "cache", "photos");
    readonly string mediaCacheDir = Path.Combine(AppContext.BaseDirectory, "cache", "media");
    readonly string messagesCacheDir = Path.Combine(AppContext.BaseDirectory, "cache", "messages");
    readonly string dialogsCachePath = Path.Combine(AppContext.BaseDirectory, "cache", "dialogs.json");

    void SetSyncState(SyncPhase phase)
    {
        if (SyncState == phase)
            return;
        SyncState = phase;
        SyncStateChanged?.Invoke(phase);
    }

    public DialogsCacheSnapshot? LoadCachedDialogs()
    {
        try
        {
            if (!File.Exists(dialogsCachePath))
                return null;
            using var fs = new FileStream(dialogsCachePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096);
            DialogsCacheSnapshot? snap = JsonSerializer.Deserialize<DialogsCacheSnapshot>(fs);
            if (snap is null)
                return null;
            if (string.IsNullOrWhiteSpace(AccountName) && !string.IsNullOrWhiteSpace(snap.AccountName))
                AccountName = snap.AccountName;
            if (AccountUserId == 0 && snap.AccountUserId != 0)
                AccountUserId = snap.AccountUserId;
            if (string.IsNullOrWhiteSpace(AccountUsername) && !string.IsNullOrWhiteSpace(snap.AccountUsername))
                AccountUsername = snap.AccountUsername;
            if (string.IsNullOrWhiteSpace(AccountPhone) && !string.IsNullOrWhiteSpace(snap.AccountPhone))
                AccountPhone = snap.AccountPhone;
            return snap;
        }
        catch
        {
            return null;
        }
    }

    public void SaveCachedDialogs(List<ChatItem> chats, List<ChatFolder> folders)
    {
        var snap = new DialogsCacheSnapshot
        {
            AccountName = AccountName,
            AccountUserId = AccountUserId,
            AccountUsername = AccountUsername,
            AccountPhone = AccountPhone,
            Chats = new List<ChatItem>(chats),
            Folders = new List<ChatFolder>(folders),
        };
        _ = Task.Run(() =>
        {
            try
            {
                lock (FileWriteLock)
                {
                    WriteJsonSafely(dialogsCachePath, snap, keepBackup: false);
                }
            }
            catch
            {
            }
        });
    }

    public Task<ChatHistoryCacheSnapshot?> LoadCachedChatMessagesAsync(long chatId)
    {
        string path = Path.Combine(messagesCacheDir, $"{chatId}.json");
        return Task.Run<ChatHistoryCacheSnapshot?>(() =>
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096);
                return JsonSerializer.Deserialize<ChatHistoryCacheSnapshot>(fs);
            }
            catch
            {
                return null;
            }
        });
    }

    public void SaveCachedChatMessagesBackground(long chatId, List<MessageItem> messages, int pinnedId, string pinnedText, long topMsgId)
    {
        if (chatId == 0 || messages.Count == 0)
            return;

        int start = Math.Max(0, messages.Count - MaxDiskCachedMessagesPerChat);
        var cloned = new List<MessageItem>(messages.Count - start);
        for (int i = start; i < messages.Count; i++)
            cloned.Add(CloneMessageForDisk(messages[i]));

        var snap = new ChatHistoryCacheSnapshot
        {
            ChatId = chatId,
            PinnedMessageId = pinnedId,
            PinnedText = pinnedText,
            LastSyncedTopMsgId = topMsgId,
            Messages = cloned,
        };
        string path = Path.Combine(messagesCacheDir, $"{chatId}.json");

        _ = Task.Run(() =>
        {
            try
            {
                lock (FileWriteLock)
                {
                    WriteJsonSafely(path, snap, keepBackup: false);
                    PruneMessageDiskCache();
                }
            }
            catch
            {
            }
        });
    }

    static MessageItem CloneMessageForDisk(MessageItem m, bool includeAlbum = true)
    {
        List<MessageItem>? albumCopy = null;
        if (includeAlbum && m.AlbumItems is { Count: > 0 } album)
        {
            albumCopy = new List<MessageItem>(album.Count);
            for (int i = 0; i < album.Count; i++)
                albumCopy.Add(CloneMessageForDisk(album[i], includeAlbum: false));
        }

        return new MessageItem
        {
            Id = m.Id,
            SenderId = m.SenderId,
            Sender = m.Sender,
            SenderInitials = m.SenderInitials,
            SenderAccentHex = m.SenderAccentHex,
            SenderHasPhoto = m.SenderHasPhoto,
            SenderPhotoId = m.SenderPhotoId,
            Text = m.Text,
            Time = m.Time,
            LocalDate = m.LocalDate,
            IsOutgoing = m.IsOutgoing,
            IsRead = m.IsRead,
            ReplyToMsgId = m.ReplyToMsgId,
            ReplySender = m.ReplySender,
            ReplySnippet = m.ReplySnippet,
            MediaKind = m.MediaKind,
            MediaBadge = m.MediaBadge,
            HasPhotoMedia = m.HasPhotoMedia,
            PhotoMediaId = m.PhotoMediaId,
            PhotoWidth = m.PhotoWidth,
            PhotoHeight = m.PhotoHeight,
            DocumentId = m.DocumentId,
            DocumentMime = m.DocumentMime,
            DocumentFileName = m.DocumentFileName,
            DocumentSize = m.DocumentSize,
            MediaDuration = m.MediaDuration,
            Waveform = m.Waveform,
            HasDocumentThumb = m.HasDocumentThumb,
            GroupedId = m.GroupedId,
            AlbumItems = albumCopy,
            ForwardedFrom = m.ForwardedFrom,
            IsEdited = m.IsEdited,
            Views = m.Views,
            Poll = m.Poll,
            InlineButtons = m.InlineButtons,
            RepliesCount = m.RepliesCount,
            HasComments = m.HasComments,
            Reactions = m.Reactions,
        };
    }

    void PruneMessageDiskCache()
    {
        try
        {
            if (!Directory.Exists(messagesCacheDir))
                return;

            var files = new List<FileInfo>();
            foreach (string path in Directory.EnumerateFiles(messagesCacheDir, "*.json"))
            {
                try { files.Add(new FileInfo(path)); } catch { }
            }

            if (files.Count <= MaxDiskCachedChats)
                return;

            files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            int toDelete = files.Count - MaxDiskCachedChats;
            for (int i = 0; i < toDelete; i++)
            {
                try { files[i].Delete(); } catch { }
            }
        }
        catch
        {
        }
    }

    public TelegramService()
    {
        Config = LoadConfig();
        UpdateProxyState();
        if (!HasCredentials())
            State = LoginState.NotConfigured;
    }

    static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "telegram.json");
    static string ConfigBackupPath => ConfigPath + ".bak";

    static void WriteJsonSafely<T>(string targetPath, T value, bool keepBackup, JsonSerializerOptions? options = null)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmpPath = MakeShortTempPath(string.IsNullOrEmpty(dir) ? AppContext.BaseDirectory : dir);
        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
        {
            JsonSerializer.Serialize(fs, value, options);
            fs.Flush(flushToDisk: true);
        }

        if (keepBackup && File.Exists(targetPath))
        {
            try
            {
                File.Copy(targetPath, targetPath + ".bak", overwrite: true);
            }
            catch
            {
            }
        }

        if (File.Exists(targetPath))
            File.Delete(targetPath);
        File.Move(tmpPath, targetPath);
    }

    static TelegramConfig? TryReadConfigFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096);
            return JsonSerializer.Deserialize<TelegramConfig>(fs);
        }
        catch
        {
            return null;
        }
    }

    static TelegramConfig LoadConfig()
    {
        TelegramConfig? cfg = TryReadConfigFile(ConfigPath);
        if (cfg is not null)
            return cfg;

        TelegramConfig? backupCfg = TryReadConfigFile(ConfigBackupPath);
        if (backupCfg is not null)
        {
            try
            {
                lock (FileWriteLock)
                {
                    WriteJsonSafely(ConfigPath, backupCfg, keepBackup: false, JsonOptions);
                }
            }
            catch
            {
            }
            return backupCfg;
        }

        return new TelegramConfig();
    }

    public void SaveConfig(TelegramConfig newConfig, bool resetClient = true)
    {
        Config = newConfig;
        UpdateProxyState();
        try
        {
            lock (FileWriteLock)
            {
                WriteJsonSafely(ConfigPath, Config, keepBackup: true, JsonOptions);
            }
        }
        catch (Exception ex)
        {
            LastError = Loc.T($"Не удалось сохранить telegram.json: {ex.Message}", $"Failed to save telegram.json: {ex.Message}");
        }

        if (resetClient)
            ResetClient();
    }

    public void ClearChatMediaHandles()
    {
        messagePhotosById.Clear();
        messageDocumentsById.Clear();
    }

    public void ClearPickerDocumentCache() => pickerDocumentsById.Clear();

    public void TrimChatMediaHandles()
    {
        TrimDictionary(messagePhotosById, MaxCachedMediaHandles, 50);
        TrimDictionary(messageDocumentsById, MaxCachedMediaHandles, 50);
    }

    static void TrimDictionary<T>(ConcurrentDictionary<long, T> dict, int maxCount, int removeCount)
    {
        if (dict.Count <= maxCount)
            return;

        int removed = 0;
        foreach (long key in dict.Keys)
        {
            if (removed >= removeCount)
                break;
            if (dict.TryRemove(key, out _))
                removed++;
        }
    }

    void ResetClient()
    {
        Client? oldClient;
        CancellationTokenSource? oldCts;
        Func<IObject, Task>? oldOtherHandler;
        lock (clientSync)
        {
            Interlocked.Increment(ref clientGeneration);
            oldCts = clientCts;
            clientCts = null;
            oldClient = client;
            client = null;
            oldOtherHandler = clientOtherHandler;
            clientOtherHandler = null;
        }

        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
            try { oldCts.Dispose(); } catch { }
        }

        if (oldClient is not null)
        {
            try { oldClient.OnUpdates -= HandleUpdatesAsync; } catch { }
            if (oldOtherHandler is not null)
            {
                try { oldClient.OnOther -= oldOtherHandler; } catch { }
            }
            try { oldClient.Dispose(); } catch { }
        }
        peersById.Clear();
        peerInfosById.Clear();
        usersById.Clear();
        chatsById.Clear();
        messagePhotosById.Clear();
        messageDocumentsById.Clear();
        pickerDocumentsById.Clear();
        noAvatarPeers.Clear();
        readOutboxMaxByChat.Clear();
        chatMemberCounts.Clear();
        pinnedByChat.Clear();
        dialogFiltersById.Clear();
        defaultUsersMuted = false;
        defaultChatsMuted = false;
        defaultBroadcastsMuted = false;
    }

    Client CreateClient()
    {
        var c = new Client(GetWTelegramConfig);
        var cts = new CancellationTokenSource();
        CancellationToken token = cts.Token;

        bool useProxy = IsUsingProxy && TryNormalizeProxyUri(Config.ProxyUrl, out Uri? proxyUri, out _) && proxyUri is not null;
        if (useProxy)
        {
            TryNormalizeProxyUri(Config.ProxyUrl, out Uri? proxyUriNonNull, out _);
            string user = Config.ProxyUser;
            string pass = Config.ProxyPass;
            c.TcpHandler = (address, port) =>
                Socks5Connector.ConnectAsync(proxyUriNonNull!, user, pass, address, port, token);
        }
        else
        {
            c.TcpHandler = (address, port) =>
                Socks5Connector.ConnectDirectAsync(address, port, token);
        }

        int gen;
        Func<IObject, Task> otherHandler;
        CancellationTokenSource? prevCts;
        lock (clientSync)
        {
            gen = Volatile.Read(ref clientGeneration);
            prevCts = clientCts;
            clientCts = cts;
            otherHandler = obj => HandleOtherAsync(obj, gen);
            clientOtherHandler = otherHandler;
        }
        if (prevCts is not null)
        {
            try { prevCts.Cancel(); } catch { }
            try { prevCts.Dispose(); } catch { }
        }

        c.OnUpdates += HandleUpdatesAsync;
        c.OnOther += otherHandler;
        return c;
    }

    Task HandleOtherAsync(IObject obj, int expectedGen)
    {
        if (Volatile.Read(ref clientGeneration) != expectedGen)
            return Task.CompletedTask;

        if (obj is ReactorError re)
        {
            SetSyncState(SyncPhase.Connecting);
            ConnectionLost?.Invoke(re.Exception?.Message ?? "Connection lost");
        }
        return Task.CompletedTask;
    }

    public async Task<bool> ReconnectAsync(CancellationToken ct = default)
    {
        ResetClient();
        LoginState state = await ConnectExistingSessionAsync(ct).ConfigureAwait(false);
        return state == LoginState.Connected;
    }

    public static bool TryNormalizeProxyUri(string? raw, out Uri? uri, out string normalized)
    {
        uri = null;
        normalized = "";
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
            trimmed = "socks5://" + trimmed;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed)
            || string.IsNullOrWhiteSpace(parsed.Host)
            || parsed.Port <= 0)
        {
            return false;
        }

        if (!parsed.Scheme.Equals("socks5", StringComparison.OrdinalIgnoreCase)
            && !parsed.Scheme.Equals("socks5h", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        uri = parsed;
        normalized = $"{parsed.Scheme.ToLowerInvariant()}://{parsed.Host}:{parsed.Port}";
        return true;
    }

    void UpdateProxyState()
    {
        bool enabled = Config.ProxyEnabled ?? !string.IsNullOrWhiteSpace(Config.ProxyUrl);
        if (enabled && TryNormalizeProxyUri(Config.ProxyUrl, out Uri? uri, out _) && uri is not null)
        {
            IsUsingProxy = true;
            ProxyLabel = $"SOCKS5 {uri.Host}:{uri.Port}";
        }
        else
        {
            IsUsingProxy = false;
            ProxyLabel = "";
        }
    }

    public bool HasCredentials() =>
        !string.IsNullOrWhiteSpace(Config.ApiId) &&
        !string.IsNullOrWhiteSpace(Config.ApiHash);

    public string SessionFilePath => Path.Combine(
        AppContext.BaseDirectory,
        string.IsNullOrWhiteSpace(Config.SessionPath) ? "WTelegram.session" : Config.SessionPath);

    public bool HasSessionFile()
    {
        try
        {
            return File.Exists(SessionFilePath) && new FileInfo(SessionFilePath).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public void DeleteSessionFile()
    {
        try
        {
            if (File.Exists(SessionFilePath))
                File.Delete(SessionFilePath);
        }
        catch
        {
        }
    }

    static bool IsCorruptedSessionException(Exception ex)
    {
        if (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
            return false;

        return ex is ArgumentNullException
            || ex.Message.Contains("session file", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("api_hash/id/key", StringComparison.OrdinalIgnoreCase);
    }

    void CaptureAccountProfile(User me)
    {
        AccountUserId = me.id;
        AccountName = TextSanitizer.CleanName(FormatUserName(me), me.username, Loc.T("Аккаунт", "Account"));
        AccountUsername = me.username ?? "";
        AccountPhone = me.phone ?? "";
        if (me.photo is UserProfilePhoto up)
        {
            AccountHasPhoto = true;
            AccountPhotoId = up.photo_id;
        }
        else
        {
            AccountHasPhoto = false;
            AccountPhotoId = 0;
        }

        usersById[me.id] = me;
        peerInfosById[me.id] = me;

        bool configChanged = Config.UserId != me.id;
        if (configChanged)
            Config.UserId = me.id;
        if (!string.IsNullOrWhiteSpace(me.phone) && !string.Equals(Config.Phone, me.phone, StringComparison.Ordinal))
        {
            Config.Phone = me.phone;
            configChanged = true;
        }
        if (configChanged)
            SaveConfig(Config, resetClient: false);
    }

    void ClearAccountProfile()
    {
        AccountUserId = 0;
        AccountName = "";
        AccountUsername = "";
        AccountPhone = "";
        AccountHasPhoto = false;
        AccountPhotoId = 0;
    }

    string? GetWTelegramConfig(string what) => what switch
    {
        "api_id" => string.IsNullOrWhiteSpace(Config.ApiId) ? null : Config.ApiId.Trim(),
        "api_hash" => string.IsNullOrWhiteSpace(Config.ApiHash) ? null : Config.ApiHash.Trim(),
        "user_id" => (Config.UserId > 0 ? Config.UserId : client?.UserId ?? 0) is long uid && uid > 0 ? uid.ToString() : null,
        "phone_number" => string.IsNullOrWhiteSpace(Config.Phone) ? null : Config.Phone.Trim(),
        "verification_code" => resumeOnlyMode || string.IsNullOrWhiteSpace(Config.VerificationCode) ? null : Config.VerificationCode.Trim(),
        "password" => resumeOnlyMode || string.IsNullOrWhiteSpace(Config.TwoFactorPassword) ? null : Config.TwoFactorPassword,
        "session_pathname" => Path.Combine(
            AppContext.BaseDirectory,
            string.IsNullOrWhiteSpace(Config.SessionPath) ? "WTelegram.session" : Config.SessionPath),
        "device_model" => "Xbox 360",
        "system_version" => "Xbox 360 Dashboard",
        "app_version" => "X360Gram 1.2",
        _ => null,
    };

    void IngestMessagesResult(Messages_MessagesBase res)
    {
        switch (res)
        {
            case Messages_Messages mm:
                IngestUsersAndChats(mm.users, mm.chats);
                break;
            case Messages_ChannelMessages cm:
                IngestUsersAndChats(cm.users, cm.chats);
                break;
        }
    }

    void TrimEntityCache<T>(ConcurrentDictionary<long, T> cache, int removeCount)
    {
        int removed = 0;
        foreach (long id in cache.Keys)
        {
            if (removed >= removeCount)
                break;
            if (id == AccountUserId || peersById.ContainsKey(id))
                continue;
            if (cache.TryRemove(id, out _))
            {
                peerInfosById.TryRemove(id, out _);
                removed++;
            }
        }
    }

    void IngestUsersAndChats(IDictionary<long, User>? users, IDictionary<long, ChatBase>? chats)
    {
        if (users is not null)
        {
            if (usersById.Count + users.Count > MaxCachedEntities)
                TrimEntityCache(usersById, Math.Max(200, users.Count));

            foreach (var kv in users)
            {
                if (kv.Value.flags.HasFlag(User.Flags.min)
                    && usersById.TryGetValue(kv.Key, out User? existing)
                    && !existing.flags.HasFlag(User.Flags.min))
                {
                    continue;
                }

                usersById[kv.Key] = kv.Value;
                peerInfosById[kv.Key] = kv.Value;
                if (kv.Value.photo is UserProfilePhoto)
                    noAvatarPeers.TryRemove(kv.Key, out _);
            }
        }
        if (chats is not null)
        {
            if (chatsById.Count + chats.Count > MaxCachedEntities)
                TrimEntityCache(chatsById, Math.Max(200, chats.Count));

            foreach (var kv in chats)
            {
                if (kv.Value is Channel newCh
                    && newCh.flags.HasFlag(Channel.Flags.min)
                    && chatsById.TryGetValue(kv.Key, out ChatBase? existingCb)
                    && existingCb is Channel existingCh
                    && !existingCh.flags.HasFlag(Channel.Flags.min))
                {
                    continue;
                }

                chatsById[kv.Key] = kv.Value;
                peerInfosById[kv.Key] = kv.Value;
                if (kv.Value.Photo is ChatPhoto)
                    noAvatarPeers.TryRemove(kv.Key, out _);
            }
        }
    }

    Task HandleUpdatesAsync(UpdatesBase updates)
    {
        try
        {
            IngestUsersAndChats(updates.Users, updates.Chats);

            Update[]? list = updates.UpdateList;
            if (list is null)
                return Task.CompletedTask;

            foreach (Update upd in list)
            {
                switch (upd)
                {
                    case UpdateNewMessage { message: Message m }:
                        RaiseIncomingMessage(m);
                        break;

                    case UpdateUserTyping ut:
                        TypingStatusChanged?.Invoke(ut.user_id, Loc.T("печатает...", "typing..."));
                        break;

                    case UpdateChatUserTyping cut:
                        {
                            string who = ResolveSenderName(cut.from_id);
                            string label = string.IsNullOrWhiteSpace(who)
                                ? Loc.T("печатает...", "typing...")
                                : Loc.T($"{who} печатает...", $"{who} is typing...");
                            TypingStatusChanged?.Invoke(cut.chat_id, label);
                            break;
                        }

                    case UpdateChannelUserTyping chut:
                        {
                            string who = ResolveSenderName(chut.from_id);
                            string label = string.IsNullOrWhiteSpace(who)
                                ? Loc.T("печатает...", "typing...")
                                : Loc.T($"{who} печатает...", $"{who} is typing...");
                            TypingStatusChanged?.Invoke(chut.channel_id, label);
                            break;
                        }

                    case UpdateUserStatus us:
                        {
                            if (usersById.TryGetValue(us.user_id, out User? user))
                                user.status = us.status;
                            string text = FormatUserStatus(us.status);
                            if (!string.IsNullOrEmpty(text))
                                UserStatusChanged?.Invoke(us.user_id, text);
                            break;
                        }

                    case UpdateReadHistoryOutbox ro:
                        {
                            long peerId = ro.peer?.ID ?? 0;
                            if (peerId != 0)
                            {
                                readOutboxMaxByChat.AddOrUpdate(peerId, ro.max_id, (_, prev) => Math.Max(prev, ro.max_id));
                                OutboxReadUpdated?.Invoke(peerId, ro.max_id);
                            }
                            break;
                        }

                    case UpdateReadChannelOutbox rco:
                        {
                            long peerId = rco.channel_id;
                            if (peerId != 0)
                            {
                                readOutboxMaxByChat.AddOrUpdate(peerId, rco.max_id, (_, prev) => Math.Max(prev, rco.max_id));
                                OutboxReadUpdated?.Invoke(peerId, rco.max_id);
                            }
                            break;
                        }

                    case UpdateMessagePoll ump:
                        {
                            PollData? updated = MapPoll(ump.poll, ump.results);
                            if (updated is not null)
                            {
                                updated.PollId = ump.poll_id;
                                PollUpdated?.Invoke(ump.poll_id, updated);
                            }
                            break;
                        }

                    case UpdateMessageReactions umr:
                        {
                            long peerId = umr.peer?.ID ?? 0;
                            if (peerId != 0)
                            {
                                List<ReactionItem> mapped = MapReactions(umr.reactions) ?? new List<ReactionItem>();
                                MessageReactionsUpdated?.Invoke(peerId, umr.msg_id, mapped);
                            }
                            break;
                        }

                    case UpdateNotifySettings uns:
                        {
                            DateTime nowUtc = GetReferenceUtcNow();
                            switch (uns.peer)
                            {
                                case NotifyUsers:
                                    defaultUsersMuted = ResolveIsMuted(uns.notify_settings, false, nowUtc);
                                    break;
                                case NotifyChats:
                                    defaultChatsMuted = ResolveIsMuted(uns.notify_settings, false, nowUtc);
                                    break;
                                case NotifyBroadcasts:
                                    defaultBroadcastsMuted = ResolveIsMuted(uns.notify_settings, false, nowUtc);
                                    break;
                                case NotifyPeer { peer: Peer p }:
                                    {
                                        long peerId = p.ID;
                                        bool isUser = usersById.ContainsKey(peerId);
                                        bool isChannel = chatsById.TryGetValue(peerId, out ChatBase? cb) && cb is Channel ch && ch.IsChannel;
                                        bool muted = ResolveIsMuted(uns.notify_settings, GetDefaultMutedForPeer(isUser, isChannel), nowUtc);
                                        ChatMuteChanged?.Invoke(peerId, muted);
                                        break;
                                    }
                            }
                            break;
                        }
                }
            }
        }
        catch
        {
            // Never allow update callback exceptions to break the MTProto receive loop.
        }

        return Task.CompletedTask;
    }

    void RaiseIncomingMessage(Message m)
    {
        if (m.Peer is null)
            return;

        MessageItem item = MapMessage(m, null);
        IncomingMessage?.Invoke(m.Peer.ID, item);
    }

    public async Task<LoginState> ConnectExistingSessionAsync(CancellationToken ct = default)
    {
        IsAuthFailure = false;
        if (!HasCredentials())
        {
            IsAuthFailure = true;
            State = LoginState.NotConfigured;
            SetSyncState(SyncPhase.Idle);
            LastError = Loc.T("Укажите API ID и API Hash (my.telegram.org).", "Enter API ID and API Hash (my.telegram.org).");
            return State;
        }

        if (!HasSessionFile())
        {
            IsAuthFailure = true;
            State = LoginState.NotConfigured;
            SetSyncState(SyncPhase.Idle);
            LastError = "";
            return State;
        }

        await connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (client?.User is not null && State == LoginState.Connected)
                return State;

            State = LoginState.Connecting;
            SetSyncState(SyncPhase.Connecting);
            LastError = "";

            Client activeClient;
            int myGen;
            CancellationTokenSource? localCts;
            lock (clientSync)
            {
                client ??= CreateClient();
                activeClient = client;
                myGen = Volatile.Read(ref clientGeneration);
                localCts = clientCts;
            }

            using CancellationTokenRegistration ctReg = ct.Register(() =>
            {
                try { localCts?.Cancel(); } catch { }
            });

            try
            {
                ct.ThrowIfCancellationRequested();

                if (activeClient.UserId == 0)
                {
                    if (Volatile.Read(ref clientGeneration) != myGen)
                        return State;
                    IsAuthFailure = true;
                    State = LoginState.NotConfigured;
                    SetSyncState(SyncPhase.Idle);
                    LastError = "";
                    return State;
                }

                resumeOnlyMode = true;
                User me;
                try
                {
                    me = await activeClient.LoginUserIfNeeded(reloginOnFailedResume: false).ConfigureAwait(false);
                }
                finally
                {
                    resumeOnlyMode = false;
                }

                if (Volatile.Read(ref clientGeneration) != myGen || ct.IsCancellationRequested)
                    return State;

                if (me is null)
                {
                    IsAuthFailure = true;
                    State = LoginState.NotConfigured;
                    SetSyncState(SyncPhase.Idle);
                    LastError = Loc.T("Сессия истекла или недействительна. Войдите заново.", "Session expired or invalid. Please sign in again.");
                    return State;
                }

                CaptureAccountProfile(me);
                State = LoginState.Connected;
                LastError = "";
                return State;
            }
            catch (Exception ex) when (IsCorruptedSessionException(ex))
            {
                if (Volatile.Read(ref clientGeneration) != myGen)
                    return State;
                ResetClient();
                DeleteSessionFile();
                IsAuthFailure = true;
                State = LoginState.NotConfigured;
                SetSyncState(SyncPhase.Idle);
                LastError = Loc.T("Файл сессии был повреждён и сброшен. Войдите заново.", "Session file was corrupted and reset. Please sign in again.");
                return State;
            }
            catch (Exception ex) when (
                ex.Message.Contains("AUTH_KEY_UNREGISTERED", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("SESSION_REVOKED", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("USER_DEACTIVATED", StringComparison.OrdinalIgnoreCase))
            {
                if (Volatile.Read(ref clientGeneration) != myGen)
                    return State;
                ResetClient();
                DeleteSessionFile();
                IsAuthFailure = true;
                State = LoginState.NotConfigured;
                SetSyncState(SyncPhase.Idle);
                LastError = Loc.T("Сессия отозвана. Войдите заново.", "Session was revoked. Please sign in again.");
                return State;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || Volatile.Read(ref clientGeneration) != myGen)
            {
                return State;
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref clientGeneration) != myGen || ct.IsCancellationRequested)
                    return State;
                State = LoginState.Error;
                SetSyncState(SyncPhase.Offline);
                LastError = ex.Message;
                return State;
            }
        }
        finally
        {
            connectLock.Release();
        }
    }

    public async Task<LoginState> ConnectAsync(CancellationToken ct = default)
    {
        if (client?.User is not null && State == LoginState.Connected)
            return State;

        return await ConnectExistingSessionAsync(ct).ConfigureAwait(false);
    }

    public async Task<LoginState> StartPhoneLoginAsync(string phone, CancellationToken ct = default)
    {
        if (!HasCredentials())
        {
            State = LoginState.NotConfigured;
            LastError = Loc.T("Сначала укажите API ID и API Hash.", "Enter API ID and API Hash first.");
            return State;
        }

        State = LoginState.Connecting;
        LastError = "";

        try
        {
            ResetClient();
            DeleteSessionFile();
            Config.Phone = phone.Trim();
            client = CreateClient();

            ct.ThrowIfCancellationRequested();
            string? needed = await client.Login(Config.Phone).ConfigureAwait(false);
            return MapLoginStepResult(needed);
        }
        catch (Exception ex) when (IsCorruptedSessionException(ex))
        {
            ResetClient();
            DeleteSessionFile();
            State = LoginState.Error;
            LastError = Loc.T("Файл сессии был сброшен. Попробуйте ещё раз.", "Session file was reset. Please try again.");
            return State;
        }
        catch (Exception ex)
        {
            State = LoginState.Error;
            LastError = ex.Message;
            return State;
        }
    }

    public async Task<LoginState> SubmitVerificationCodeAsync(string code, CancellationToken ct = default)
    {
        if (client is null)
        {
            State = LoginState.NotConfigured;
            LastError = Loc.T("Сначала запросите код подтверждения.", "Request a verification code first.");
            return State;
        }

        State = LoginState.Connecting;
        LastError = "";

        try
        {
            ct.ThrowIfCancellationRequested();
            string? needed = await client.Login(code.Trim()).ConfigureAwait(false);
            return MapLoginStepResult(needed);
        }
        catch (Exception ex)
        {
            State = LoginState.NeedCode;
            LastError = ex.Message;
            return State;
        }
    }

    public async Task<LoginState> SubmitPasswordAsync(string password, CancellationToken ct = default)
    {
        if (client is null)
        {
            State = LoginState.NotConfigured;
            LastError = Loc.T("Сессия входа сброшена. Начните вход заново.", "Sign-in session was reset. Please start again.");
            return State;
        }

        State = LoginState.Connecting;
        LastError = "";

        try
        {
            ct.ThrowIfCancellationRequested();
            string? needed = await client.Login(password).ConfigureAwait(false);
            return MapLoginStepResult(needed);
        }
        catch (Exception ex)
        {
            State = LoginState.NeedPassword;
            LastError = ex.Message;
            return State;
        }
    }

    LoginState MapLoginStepResult(string? needed)
    {
        if (client?.User is not null)
        {
            CaptureAccountProfile(client.User);
            State = LoginState.Connected;
            LastError = "";
            return State;
        }

        if (needed == "verification_code")
        {
            State = LoginState.NeedCode;
            LastError = "";
            return State;
        }

        if (needed == "password")
        {
            State = LoginState.NeedPassword;
            LastError = "";
            return State;
        }

        State = LoginState.Error;
        LastError = string.IsNullOrWhiteSpace(needed)
            ? Loc.T("Не удалось завершить вход.", "Could not complete sign-in.")
            : Loc.T($"Требуется поле входа: {needed}", $"Sign-in field required: {needed}");
        return State;
    }

    public async Task<LoginState> LoginWithQrCodeAsync(Action<string, DateTime> onQrUrl, CancellationToken ct = default)
    {
        if (!HasCredentials())
        {
            State = LoginState.NotConfigured;
            LastError = Loc.T("Сначала укажите API ID и API Hash (my.telegram.org).", "Enter API ID and API Hash first (my.telegram.org).");
            return State;
        }

        State = LoginState.Connecting;
        LastError = "";

        try
        {
            ResetClient();
            DeleteSessionFile();
            client = CreateClient();

            User me = await client.LoginWithQRCode(onQrUrl, ct: ct).ConfigureAwait(false);
            CaptureAccountProfile(me);
            State = LoginState.Connected;
            LastError = "";
            return State;
        }
        catch (OperationCanceledException)
        {
            State = LoginState.NotConfigured;
            LastError = "";
            return State;
        }
        catch (RpcException rex) when (rex.Message.Contains("SESSION_PASSWORD_NEEDED", StringComparison.OrdinalIgnoreCase))
        {
            State = LoginState.NeedPassword;
            LastError = Loc.T("QR подтверждён! Введите облачный пароль 2FA.", "QR confirmed! Enter your 2FA cloud password.");
            return State;
        }
        catch (Exception ex) when (IsCorruptedSessionException(ex))
        {
            ResetClient();
            DeleteSessionFile();
            State = LoginState.Error;
            LastError = Loc.T("Повреждённый файл сессии сброшен. Попробуйте войти по QR ещё раз.", "Corrupted session file was reset. Try QR sign-in again.");
            return State;
        }
        catch (Exception ex)
        {
            State = LoginState.Error;
            LastError = ex.Message;
            return State;
        }
    }

    public async Task LogoutAsync()
    {
        if (client is not null)
        {
            try
            {
                await client.Auth_LogOut().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        ResetClient();
        DeleteSessionFile();
        try { if (File.Exists(dialogsCachePath)) File.Delete(dialogsCachePath); } catch { }
        ClearDirectoryFiles(messagesCacheDir);
        ClearAccountProfile();
        Config.UserId = 0;
        SaveConfig(Config, resetClient: false);
        State = LoginState.NotConfigured;
        SetSyncState(SyncPhase.Idle);
        LastError = "";
    }

    public long GetDiskCacheSizeBytes() => GetDiskCacheBreakdown().Total;

    public (long Avatars, long Photos, long Media, long Messages, long Total) GetDiskCacheBreakdown()
    {
        long avatars = MeasureDirSize(avatarCacheDir);
        long photos = MeasureDirSize(photoCacheDir);
        long media = MeasureDirSize(mediaCacheDir);
        long messages = MeasureDirSize(messagesCacheDir);
        long dialogs = 0;
        try
        {
            if (File.Exists(dialogsCachePath))
                dialogs = new FileInfo(dialogsCachePath).Length;
        }
        catch
        {
        }
        return (avatars, photos, media, messages + dialogs, avatars + photos + media + messages + dialogs);
    }

    public Task<(long Avatars, long Photos, long Media, long Messages, long Total)> GetDiskCacheBreakdownAsync() =>
        Task.Run(GetDiskCacheBreakdown);

    public void ClearMediaCache()
    {
        ClearDirectoryFiles(photoCacheDir);
        ClearDirectoryFiles(mediaCacheDir);
    }

    public Task EnforceCacheSizeLimitAsync()
    {
        int limitMb = Config.CacheLimitMb;
        if (limitMb <= 0)
            return Task.CompletedTask;

        long limitBytes = limitMb * 1024L * 1024L;
        return Task.Run(() =>
        {
            try
            {
                var files = new List<(string Path, long Length, DateTime ModifiedUtc)>();
                long total = 0;
                foreach (string dir in new[] { photoCacheDir, mediaCacheDir, avatarCacheDir })
                {
                    if (!Directory.Exists(dir))
                        continue;
                    foreach (string path in Directory.EnumerateFiles(dir))
                    {
                        try
                        {
                            var fi = new FileInfo(path);
                            files.Add((path, fi.Length, fi.LastWriteTimeUtc));
                            total += fi.Length;
                        }
                        catch
                        {
                        }
                    }
                }

                if (total <= limitBytes)
                    return;

                files.Sort((a, b) => a.ModifiedUtc.CompareTo(b.ModifiedUtc));
                for (int i = 0; i < files.Count && total > limitBytes; i++)
                {
                    try
                    {
                        File.Delete(files[i].Path);
                        total -= files[i].Length;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        });
    }

    static long MeasureDirSize(string dir)
    {
        long total = 0;
        try
        {
            if (!Directory.Exists(dir))
                return 0;
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch
        {
        }
        return total;
    }

    public void ClearDiskCache()
    {
        noAvatarPeers.Clear();
        pinnedByChat.Clear();
        dialogFiltersById.Clear();
        try { if (File.Exists(dialogsCachePath)) File.Delete(dialogsCachePath); } catch { }
        foreach (string dir in new[] { avatarCacheDir, photoCacheDir, mediaCacheDir, messagesCacheDir })
            ClearDirectoryFiles(dir);
    }

    static void ClearDirectoryFiles(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return;
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch
        {
        }
    }

    DateTime GetReferenceUtcNow()
    {
        DateTime nowUtc = DateTime.UtcNow;
        if (client?.TLConfig is { date: DateTime serverDate }
            && serverDate > new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            && Math.Abs((nowUtc - serverDate).TotalDays) > 1)
        {
            return serverDate;
        }
        return nowUtc;
    }

    static bool ResolveIsMuted(PeerNotifySettings? settings, bool fallbackDefault, DateTime nowUtc)
    {
        if (settings is null)
            return fallbackDefault;

        if (settings.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && settings.silent)
            return true;

        if (settings.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until))
        {
            if (settings.mute_until != default && (settings.mute_until.Year >= 2038 || settings.mute_until > nowUtc))
                return true;
            return false;
        }

        if (settings.flags.HasFlag(PeerNotifySettings.Flags.has_silent))
            return false;

        return fallbackDefault;
    }

    bool GetDefaultMutedForPeer(bool isUser, bool isChannel) =>
        isUser ? defaultUsersMuted : (isChannel ? defaultBroadcastsMuted : defaultChatsMuted);

    async Task RefreshDefaultNotifySettingsAsync(DateTime nowUtc, CancellationToken ct)
    {
        if (client is null)
            return;

        async Task<bool> FetchDefaultMutedAsync(InputNotifyPeerBase target)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                PeerNotifySettings ns = await client.Account_GetNotifySettings(target).ConfigureAwait(false);
                return ResolveIsMuted(ns, fallbackDefault: false, nowUtc);
            }
            catch
            {
                return false;
            }
        }

        defaultUsersMuted = await FetchDefaultMutedAsync(new InputNotifyUsers()).ConfigureAwait(false);
        defaultChatsMuted = await FetchDefaultMutedAsync(new InputNotifyChats()).ConfigureAwait(false);
        defaultBroadcastsMuted = await FetchDefaultMutedAsync(new InputNotifyBroadcasts()).ConfigureAwait(false);
    }

    public async Task<List<ChatItem>> GetChatsAsync(CancellationToken ct = default)
    {
        LoginState state = await ConnectAsync(ct).ConfigureAwait(false);
        Client? activeClient = client;
        int myGen = Volatile.Read(ref clientGeneration);
        if (state != LoginState.Connected || activeClient is null)
            return new List<ChatItem>();

        try
        {
            SetSyncState(SyncPhase.Updating);
            Messages_Dialogs dialogs = await activeClient.Messages_GetAllDialogs().ConfigureAwait(false);
            if (Volatile.Read(ref clientGeneration) != myGen || ct.IsCancellationRequested)
                return new List<ChatItem>();
            peersById.Clear();
            peerInfosById.Clear();
            readOutboxMaxByChat.Clear();

            IngestUsersAndChats(dialogs.users, dialogs.chats);

            DateTime nowUtc = GetReferenceUtcNow();
            await RefreshDefaultNotifySettingsAsync(nowUtc, ct).ConfigureAwait(false);
            var result = new List<ChatItem>();
            foreach (DialogBase dialogBase in dialogs.dialogs)
            {
                if (dialogBase is not Dialog dialog)
                    continue;

                long peerId = dialog.peer.ID;
                IPeerInfo? info = dialogs.UserOrChat(dialog.peer);
                if (info is null)
                    continue;

                peersById[peerId] = info.ToInputPeer();
                peerInfosById[peerId] = info;

                string title = info switch
                {
                    User u => TextSanitizer.CleanName(FormatUserName(u), u.username, Loc.T($"Чат {peerId}", $"Chat {peerId}")),
                    ChatBase c => TextSanitizer.CleanName(c.Title, fallback: Loc.T($"Чат {peerId}", $"Chat {peerId}")),
                    _ => Loc.T($"Чат {peerId}", $"Chat {peerId}"),
                };

                string subtitle = info switch
                {
                    User u => BuildUserSubtitle(u),
                    Channel ch => ch.IsChannel ? Loc.T("Канал", "Channel") : Loc.T("Супергруппа", "Supergroup"),
                    Chat => Loc.T("Группа", "Group"),
                    _ => Loc.T("Чат", "Chat"),
                };

                bool isUser = false, isContact = false, isBot = false, isGroup = false, isChannel = false;
                bool hasPhoto = false;
                long photoId = 0;
                int participantsCount = 0;

                switch (info)
                {
                    case User u:
                        isUser = true;
                        isContact = u.flags.HasFlag(User.Flags.contact);
                        isBot = u.flags.HasFlag(User.Flags.bot);
                        if (u.photo is UserProfilePhoto up)
                        {
                            hasPhoto = true;
                            photoId = up.photo_id;
                        }
                        break;
                    case Channel ch:
                        isChannel = ch.IsChannel;
                        isGroup = !ch.IsChannel;
                        participantsCount = ch.participants_count;
                        if (ch.photo is ChatPhoto cp)
                        {
                            hasPhoto = true;
                            photoId = cp.photo_id;
                        }
                        break;
                    case Chat c:
                        isGroup = true;
                        participantsCount = c.participants_count;
                        if (c.photo is ChatPhoto cp2)
                        {
                            hasPhoto = true;
                            photoId = cp2.photo_id;
                        }
                        break;
                }

                if (participantsCount > 0)
                    subtitle = FormatMembersSubtitle(participantsCount, 0, isChannel);

                bool defaultMuted = GetDefaultMutedForPeer(isUser, isChannel);
                bool isMuted = ResolveIsMuted(dialog.notify_settings, defaultMuted, nowUtc);

                MessageBase? topMsg = dialogs.messages.FirstOrDefault(m => m.ID == dialog.top_message && m.Peer?.ID == peerId);
                readOutboxMaxByChat[peerId] = dialog.read_outbox_max_id;
                bool lastIsOutgoing = topMsg is Message tmOut && tmOut.flags.HasFlag(Message.Flags.out_) && !isChannel;
                string lastText = topMsg switch
                {
                    Message m => TextSanitizer.Clean(BuildPreviewText(m)),
                    MessageService => Loc.T("Сервисное сообщение", "Service message"),
                    _ => "",
                };
                string timeText = topMsg is Message tm ? FormatTime(tm.date.ToLocalTime()) : "";

                result.Add(new ChatItem
                {
                    Id = peerId,
                    Title = title,
                    Subtitle = subtitle,
                    LastMessage = lastText.Replace('\n', ' '),
                    Time = timeText,
                    Unread = dialog.unread_count,
                    Initials = TextSanitizer.BuildInitials(title),
                    AccentHex = AvatarColorFor(peerId),
                    IsUser = isUser,
                    IsContact = isContact,
                    IsBot = isBot,
                    IsGroup = isGroup,
                    IsChannel = isChannel,
                    IsMuted = isMuted,
                    IsPinned = dialog.flags.HasFlag(Dialog.Flags.pinned),
                    IsArchived = dialog.folder_id == 1,
                    HasUnread = dialog.unread_count > 0 || dialog.flags.HasFlag(Dialog.Flags.unread_mark),
                    HasPhoto = hasPhoto,
                    PhotoId = photoId,
                    ReadOutboxMaxId = dialog.read_outbox_max_id,
                    LastMessageId = topMsg?.ID ?? 0,
                    LastMessageIsOutgoing = lastIsOutgoing,
                    ParticipantsCount = participantsCount,
                    CanSendMessages = ComputeCanSendMessages(info),
                    IsNotMember = ComputeIsNotMember(info),
                    IsForum = info is Channel fch0 && fch0.flags.HasFlag(Channel.Flags.forum),
                });
            }

            dialogs = null!;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            LastError = "";
            SetSyncState(SyncPhase.Connected);
            return result;
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref clientGeneration) != myGen || ct.IsCancellationRequested)
                return new List<ChatItem>();
            State = LoginState.Error;
            SetSyncState(SyncPhase.Offline);
            LastError = ex.Message;
            return new List<ChatItem>();
        }
    }

    public async Task<List<ChatFolder>> GetFoldersAsync(CancellationToken ct = default)
    {
        var folders = new List<ChatFolder>();
        if (State != LoginState.Connected || client is null)
        {
            folders.Add(new ChatFolder { Id = 0, Title = Loc.T("Все", "All"), IsAllChats = true });
            return folders;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_DialogFilters res = await client.Messages_GetDialogFilters().ConfigureAwait(false);
            long selfId = client.User?.id ?? 0;
            dialogFiltersById.Clear();

            foreach (DialogFilterBase fb in res.filters)
            {
                switch (fb)
                {
                    case null:
                        folders.Add(new ChatFolder { Id = 0, Title = Loc.T("Все", "All"), IsAllChats = true });
                        break;

                    case DialogFilter f:
                        {
                            string title = TextSanitizer.CleanName(f.title?.text, fallback: Loc.T("Папка", "Folder"));
                            var folder = new ChatFolder
                            {
                                Id = f.id,
                                Title = title,
                                IncludeContacts = f.flags.HasFlag(DialogFilter.Flags.contacts),
                                IncludeNonContacts = f.flags.HasFlag(DialogFilter.Flags.non_contacts),
                                IncludeGroups = f.flags.HasFlag(DialogFilter.Flags.groups),
                                IncludeBroadcasts = f.flags.HasFlag(DialogFilter.Flags.broadcasts),
                                IncludeBots = f.flags.HasFlag(DialogFilter.Flags.bots),
                                ExcludeMuted = f.flags.HasFlag(DialogFilter.Flags.exclude_muted),
                                ExcludeRead = f.flags.HasFlag(DialogFilter.Flags.exclude_read),
                                ExcludeArchived = f.flags.HasFlag(DialogFilter.Flags.exclude_archived),
                            };
                            AddPeerIds(f.pinned_peers, selfId, folder.PinnedPeerIds);
                            AddPeerIds(f.include_peers, selfId, folder.IncludedPeerIds);
                            AddPeerIds(f.exclude_peers, selfId, folder.ExcludedPeerIds);
                            dialogFiltersById[f.id] = f;
                            folders.Add(folder);
                            break;
                        }

                    case DialogFilterChatlist cl:
                        {
                            string title = TextSanitizer.CleanName(cl.title?.text, fallback: Loc.T("Папка", "Folder"));
                            var folder = new ChatFolder
                            {
                                Id = cl.id,
                                Title = title,
                            };
                            AddPeerIds(cl.pinned_peers, selfId, folder.PinnedPeerIds);
                            AddPeerIds(cl.include_peers, selfId, folder.IncludedPeerIds);
                            dialogFiltersById[cl.id] = cl;
                            folders.Add(folder);
                            break;
                        }
                }
            }
        }
        catch
        {
            // Keep fallback "Все" folder if dialog filters request fails.
        }

        if (!folders.Any(f => f.IsAllChats))
            folders.Insert(0, new ChatFolder { Id = 0, Title = Loc.T("Все", "All"), IsAllChats = true });

        return folders;
    }

    static void AddPeerIds(InputPeer[]? peers, long selfId, ICollection<long> target)
    {
        if (peers is null)
            return;

        foreach (InputPeer p in peers)
        {
            long id = ExtractPeerId(p, selfId);
            if (id != 0)
                target.Add(id);
        }
    }

    static long ExtractPeerId(InputPeer? peer, long selfId) => peer switch
    {
        InputPeerUser u => u.user_id,
        InputPeerChat c => c.chat_id,
        InputPeerChannel ch => ch.channel_id,
        InputPeerSelf => selfId,
        _ => 0,
    };

    public async Task MarkAsReadAsync(long chatId, int maxMessageId)
    {
        if (State != LoginState.Connected || client is null || maxMessageId <= 0)
            return;

        try
        {
            if (chatsById.TryGetValue(chatId, out ChatBase? cb) && cb is Channel ch)
                await client.Channels_ReadHistory(ch, maxMessageId).ConfigureAwait(false);
            else if (peersById.TryGetValue(chatId, out InputPeer? peer))
                await client.Messages_ReadHistory(peer, maxMessageId).ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal.
        }
    }

    static bool HasCachedFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    static string? FinalizeTempFile(string tmpPath, string diskPath)
    {
        try
        {
            if (HasCachedFile(diskPath))
            {
                try { File.Delete(tmpPath); } catch { }
                return diskPath;
            }
            if (File.Exists(diskPath))
                File.Delete(diskPath);
            File.Move(tmpPath, diskPath);
            return diskPath;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            return HasCachedFile(diskPath) ? diskPath : null;
        }
    }

    public async Task<string?> GetAvatarFilePathAsync(long peerId, long photoId, CancellationToken ct = default)
    {
        if (photoId == 0)
            return null;

        string diskPath = Path.Combine(avatarCacheDir, $"a_{unchecked((ulong)photoId):x}.jpg");
        if (HasCachedFile(diskPath))
            return diskPath;

        if (noAvatarPeers.ContainsKey(peerId))
            return null;

        if (State != LoginState.Connected || client is null || !peerInfosById.TryGetValue(peerId, out IPeerInfo? info))
            return null;

        await avatarSemaphore.WaitAsync(ct).ConfigureAwait(false);
        string tmpPath = MakeShortTempPath(avatarCacheDir);
        try
        {
            if (HasCachedFile(diskPath))
                return diskPath;
            if (noAvatarPeers.ContainsKey(peerId))
                return null;

            Directory.CreateDirectory(avatarCacheDir);
            Storage_FileType fileType;
            long written;
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
            {
                fileType = await client.DownloadProfilePhotoAsync(info, fs, big: false, miniThumb: false)
                    .ConfigureAwait(false);
                written = fs.Length;
            }

            if (fileType == Storage_FileType.unknown || written == 0)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                noAvatarPeers[peerId] = 1;
                return null;
            }

            return FinalizeTempFile(tmpPath, diskPath);
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            return null;
        }
        finally
        {
            avatarSemaphore.Release();
        }
    }

    public async Task<string?> DownloadMessagePhotoFileAsync(long photoId, bool fullSize, CancellationToken ct = default)
    {
        string suffix = fullSize ? "f" : "t";
        string diskPath = Path.Combine(photoCacheDir, $"p{suffix}_{unchecked((ulong)photoId):x}.jpg");
        if (HasCachedFile(diskPath))
            return diskPath;

        if (State != LoginState.Connected || client is null || !messagePhotosById.TryGetValue(photoId, out Photo? photo))
            return null;

        PhotoSizeBase? chosenSize = PickPhotoSize(photo, fullSize);
        if (chosenSize is null)
            return null;

        await photoSemaphore.WaitAsync(ct).ConfigureAwait(false);
        string tmpPath = MakeShortTempPath(photoCacheDir);
        try
        {
            if (HasCachedFile(diskPath))
                return diskPath;

            Directory.CreateDirectory(photoCacheDir);
            Storage_FileType ft;
            long written;
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
            {
                ft = await client.DownloadFileAsync(photo, fs, chosenSize).ConfigureAwait(false);
                written = fs.Length;
            }

            if (ft == Storage_FileType.unknown || written == 0)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                return null;
            }

            return FinalizeTempFile(tmpPath, diskPath);
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            return null;
        }
        finally
        {
            photoSemaphore.Release();
        }
    }

    static bool HasDownloadableOrCachedThumb(Document doc) =>
        PickBestDocumentThumb(doc) is not null
        || PickCachedDocumentThumb(doc) is not null
        || PickStrippedDocumentThumb(doc) is not null;

    static PhotoStrippedSize? PickStrippedDocumentThumb(Document doc)
    {
        if (doc.thumbs is null || doc.thumbs.Length == 0)
            return null;

        for (int i = 0; i < doc.thumbs.Length; i++)
        {
            if (doc.thumbs[i] is PhotoStrippedSize pss && pss.bytes is { Length: >= 3 })
                return pss;
        }
        return null;
    }

    static PhotoSizeBase? PickBestDocumentThumb(Document doc)
    {
        if (doc.thumbs is null || doc.thumbs.Length == 0)
            return null;

        PhotoSizeBase? best = null;
        int bestW = -1;
        for (int i = 0; i < doc.thumbs.Length; i++)
        {
            switch (doc.thumbs[i])
            {
                case PhotoSize ps when ps.w > bestW:
                    best = ps;
                    bestW = ps.w;
                    break;
                case PhotoSizeProgressive psp when psp.w > bestW:
                    best = psp;
                    bestW = psp.w;
                    break;
            }
        }
        return best;
    }

    static PhotoCachedSize? PickCachedDocumentThumb(Document doc)
    {
        if (doc.thumbs is null || doc.thumbs.Length == 0)
            return null;

        PhotoCachedSize? best = null;
        int bestW = -1;
        for (int i = 0; i < doc.thumbs.Length; i++)
        {
            if (doc.thumbs[i] is PhotoCachedSize pcs && pcs.bytes is { Length: > 0 } && pcs.w > bestW)
            {
                best = pcs;
                bestW = pcs.w;
            }
        }
        return best;
    }

    async Task<Photo?> RefreshPhotoFromMessageAsync(long chatId, int messageId, long photoId, CancellationToken ct)
    {
        if (client is null || State != LoginState.Connected || chatId == 0 || messageId <= 0)
            return null;

        try
        {
            ct.ThrowIfCancellationRequested();
            var inputIds = new InputMessage[] { new InputMessageID { id = messageId } };
            Messages_MessagesBase res = await FetchMessagesByIdAsync(chatId, inputIds).ConfigureAwait(false);
            foreach (MessageBase mb in res.Messages)
            {
                if (mb is Message m && m.media is MessageMediaPhoto { photo: Photo fresh })
                {
                    messagePhotosById[fresh.id] = fresh;
                    if (photoId == 0 || fresh.id == photoId)
                        return fresh;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }
        return null;
    }

    static string GuessDocumentExtension(MessageItem msg)
    {
        string nameExt = !string.IsNullOrWhiteSpace(msg.DocumentFileName)
            ? Path.GetExtension(msg.DocumentFileName).TrimStart('.').ToLowerInvariant()
            : "";
        if (!string.IsNullOrWhiteSpace(nameExt))
            return nameExt.Length > 6 ? nameExt[..6] : nameExt;

        string mime = (msg.DocumentMime ?? "").ToLowerInvariant();
        if (mime.Contains("webm")) return "webm";
        if (mime.Contains("mp4") || mime.Contains("m4v")) return "mp4";
        if (mime.Contains("quicktime")) return "mov";
        if (mime.Contains("matroska")) return "mkv";
        if (mime.Contains("webp")) return "webp";
        if (mime.Contains("png")) return "png";
        if (mime.Contains("jpeg") || mime.Contains("jpg")) return "jpg";
        if (mime.Contains("gif")) return "gif";
        if (mime.Contains("mpeg")) return "mp3";
        if (mime.Contains("ogg") || mime.Contains("opus")) return "ogg";
        if (mime.Contains("wav")) return "wav";
        if (mime.Contains("flac")) return "flac";
        if (mime.Contains("pdf")) return "pdf";
        if (mime.Contains("zip")) return "zip";
        if (mime.Contains("tgs") || mime.Contains("tgsticker")) return "tgs";

        return msg.MediaKind switch
        {
            MediaKind.Photo => "jpg",
            MediaKind.Video or MediaKind.VideoNote or MediaKind.Gif => "mp4",
            MediaKind.Voice => "ogg",
            MediaKind.Audio => "mp3",
            MediaKind.Sticker => "webp",
            _ => "bin",
        };
    }

    public static string SuggestSaveFileName(MessageItem msg)
    {
        string ext = GuessDocumentExtension(msg);
        if (!string.IsNullOrWhiteSpace(msg.DocumentFileName))
            return FileBrowserOverlay.SanitizeFatxFileName(msg.DocumentFileName, $"file_{msg.Id}", "." + ext);

        string prefix = msg.MediaKind switch
        {
            MediaKind.Photo => "photo",
            MediaKind.Video => "video",
            MediaKind.VideoNote => "round",
            MediaKind.Voice => "voice",
            MediaKind.Audio => "audio",
            MediaKind.Gif => "gif",
            MediaKind.Sticker => "sticker",
            _ => msg.HasPhotoMedia ? "photo" : "file",
        };

        return FileBrowserOverlay.SanitizeFatxFileName($"{prefix}_{msg.Id}.{ext}", prefix, "." + ext);
    }

    static async Task StreamCopyToFileAsync(string srcPath, string dstPath, Action<long, long>? onProgress, CancellationToken ct)
    {
        long total = 0;
        try { total = new FileInfo(srcPath).Length; } catch { }
        long copied = 0;
        var buffer = new byte[4096];
        using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096))
        using (var dst = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
        {
            int read;
            while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                copied += read;
                onProgress?.Invoke(copied, total);
            }
        }
    }

    public async Task<string?> SaveMessageMediaToFileAsync(
        long chatId,
        MessageItem msg,
        string destDir,
        string desiredFileName,
        Action<long, long>? onProgress = null,
        CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(destDir);
        }
        catch (Exception ex)
        {
            LastError = Loc.T($"Не удалось создать папку: {ex.Message}", $"Failed to create folder: {ex.Message}");
            return null;
        }

        string finalPath = FileBrowserOverlay.EnsureUniquePath(destDir, desiredFileName);
        string tmpPath = MakeShortTempPath(destDir);

        try
        {
            if (msg.HasPhotoMedia && msg.PhotoMediaId != 0)
            {
                string cachedFull = Path.Combine(photoCacheDir, $"pf_{unchecked((ulong)msg.PhotoMediaId):x}.jpg");
                string cachedThumb = Path.Combine(photoCacheDir, $"pt_{unchecked((ulong)msg.PhotoMediaId):x}.jpg");

                Photo? photo = null;
                if (!messagePhotosById.TryGetValue(msg.PhotoMediaId, out photo) && State == LoginState.Connected && client is not null)
                    photo = await RefreshPhotoFromMessageAsync(chatId, (int)msg.Id, msg.PhotoMediaId, ct).ConfigureAwait(false);

                if (photo is not null && State == LoginState.Connected && client is not null)
                {
                    PhotoSizeBase? largest = photo.sizes?.OfType<PhotoSize>().OrderBy(s => s.w).LastOrDefault();
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        try
                        {
                            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
                                await client.DownloadFileAsync(photo, fs, largest, (t, tot) => onProgress?.Invoke(t, tot)).ConfigureAwait(false);

                            if (File.Exists(finalPath))
                                File.Delete(finalPath);
                            File.Move(tmpPath, finalPath);
                            LastError = "";
                            return finalPath;
                        }
                        catch (RpcException rex) when (attempt == 0 && rex.Message.Contains("FILE_REFERENCE", StringComparison.OrdinalIgnoreCase))
                        {
                            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                            Photo? refreshed = await RefreshPhotoFromMessageAsync(chatId, (int)msg.Id, msg.PhotoMediaId, ct).ConfigureAwait(false);
                            if (refreshed is null)
                                break;
                            photo = refreshed;
                            largest = photo.sizes?.OfType<PhotoSize>().OrderBy(s => s.w).LastOrDefault();
                        }
                    }
                }

                string? fallbackCache = HasCachedFile(cachedFull) ? cachedFull : (HasCachedFile(cachedThumb) ? cachedThumb : null);
                if (fallbackCache is not null)
                {
                    await StreamCopyToFileAsync(fallbackCache, tmpPath, onProgress, ct).ConfigureAwait(false);
                    if (File.Exists(finalPath))
                        File.Delete(finalPath);
                    File.Move(tmpPath, finalPath);
                    LastError = "";
                    return finalPath;
                }

                LastError = Loc.T("Фото недоступно для сохранения.", "Photo is unavailable to save.");
                return null;
            }

            if (msg.DocumentId != 0)
            {
                string ext = GuessDocumentExtension(msg);
                string cachedDoc = Path.Combine(mediaCacheDir, $"m_{unchecked((ulong)msg.DocumentId):x}.{ext}");
                if (HasCachedFile(cachedDoc))
                {
                    await StreamCopyToFileAsync(cachedDoc, tmpPath, onProgress, ct).ConfigureAwait(false);
                    if (File.Exists(finalPath))
                        File.Delete(finalPath);
                    File.Move(tmpPath, finalPath);
                    LastError = "";
                    return finalPath;
                }

                if (State != LoginState.Connected || client is null)
                {
                    LastError = Loc.T("Нет подключения к Telegram.", "Not connected to Telegram.");
                    return null;
                }

                Document? doc = null;
                if (!messageDocumentsById.TryGetValue(msg.DocumentId, out doc) && !pickerDocumentsById.TryGetValue(msg.DocumentId, out doc))
                    doc = await RefreshDocumentFromMessageAsync(chatId, (int)msg.Id, msg.DocumentId, ct).ConfigureAwait(false);

                if (doc is null)
                {
                    LastError = Loc.T("Медиафайл недоступен.", "Media file unavailable.");
                    return null;
                }

                if (doc.size > MaxSaveDownloadBytes)
                {
                    LastError = Loc.T("Файл слишком большой (> 512 МБ).", "File is too large (> 512 MB).");
                    return null;
                }

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
                            await client.DownloadFileAsync(doc, fs, (PhotoSizeBase?)null, (t, tot) => onProgress?.Invoke(t, tot)).ConfigureAwait(false);

                        if (File.Exists(finalPath))
                            File.Delete(finalPath);
                        File.Move(tmpPath, finalPath);
                        LastError = "";
                        return finalPath;
                    }
                    catch (RpcException rex) when (attempt == 0 && rex.Message.Contains("FILE_REFERENCE", StringComparison.OrdinalIgnoreCase))
                    {
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                        Document? refreshed = await RefreshDocumentFromMessageAsync(chatId, (int)msg.Id, msg.DocumentId, ct).ConfigureAwait(false);
                        if (refreshed is null)
                            throw;
                        doc = refreshed;
                    }
                }
            }

            LastError = Loc.T("В сообщении нет медиафайла.", "Message has no media file.");
            return null;
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            LastError = Loc.T($"Ошибка сохранения: {ex.Message}", $"Save error: {ex.Message}");
            return null;
        }
    }

    async Task<Document?> RefreshDocumentFromMessageAsync(long chatId, int messageId, long docId, CancellationToken ct)
    {
        if (client is null || State != LoginState.Connected || chatId == 0 || messageId <= 0)
            return null;

        try
        {
            ct.ThrowIfCancellationRequested();
            var inputIds = new InputMessage[] { new InputMessageID { id = messageId } };
            Messages_MessagesBase res = await FetchMessagesByIdAsync(chatId, inputIds).ConfigureAwait(false);
            foreach (MessageBase mb in res.Messages)
            {
                if (mb is Message m && m.media is MessageMediaDocument { document: Document fresh })
                {
                    messageDocumentsById[fresh.id] = fresh;
                    if (docId == 0 || fresh.id == docId)
                        return fresh;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }
        return null;
    }

    async Task<(string? Path, bool AuthOrRefError, string Error)> TryDownloadDocThumbToFileAsync(
        Document doc,
        string tmpPath,
        string diskPath,
        bool allowLargeDirect,
        CancellationToken ct)
    {
        string lastErr = "";
        bool refError = false;
        Directory.CreateDirectory(photoCacheDir);

        // 1. Prefer server-generated PhotoSize / PhotoSizeProgressive thumbnail (matches picker behavior).
        PhotoSizeBase? thumb = PickBestDocumentThumb(doc);
        if (thumb is not null)
        {
            try
            {
                long written;
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
                {
                    await client!.DownloadFileAsync(doc, fs, thumb).ConfigureAwait(false);
                    written = fs.Length;
                }
                if (written > 0)
                    return (FinalizeTempFile(tmpPath, diskPath), false, "");
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
            catch (RpcException rex)
            {
                lastErr = rex.Message;
                refError |= rex.Message.Contains("FILE_REFERENCE", StringComparison.OrdinalIgnoreCase);
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        // 2. Inline PhotoCachedSize thumbnail (zero RPCs).
        PhotoCachedSize? cachedThumb = PickCachedDocumentThumb(doc);
        if (cachedThumb is not null)
        {
            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
                {
                    await fs.WriteAsync(cachedThumb.bytes, ct).ConfigureAwait(false);
                }
                return (FinalizeTempFile(tmpPath, diskPath), false, "");
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        // 3. Direct download fallback for small static WebP/PNG/JPEG stickers.
        long maxDirectSize = allowLargeDirect ? 512 * 1024 : 256 * 1024;
        bool isSmallStatic =
            doc.size > 0 && doc.size <= maxDirectSize
            && (string.Equals(doc.mime_type, "image/webp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(doc.mime_type, "image/png", StringComparison.OrdinalIgnoreCase)
                || string.Equals(doc.mime_type, "image/jpeg", StringComparison.OrdinalIgnoreCase));

        if (isSmallStatic)
        {
            try
            {
                long directWritten;
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
                {
                    await client!.DownloadFileAsync(doc, fs).ConfigureAwait(false);
                    directWritten = fs.Length;
                }
                if (directWritten > 0)
                    return (FinalizeTempFile(tmpPath, diskPath), false, "");
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
            catch (RpcException rex)
            {
                lastErr = rex.Message;
                refError |= rex.Message.Contains("FILE_REFERENCE", StringComparison.OrdinalIgnoreCase);
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        // 4. Inflated PhotoStrippedSize fallback (WTelegramClient's built-in InflateStrippedThumb -> JPEG).
        PhotoStrippedSize? stripped = PickStrippedDocumentThumb(doc);
        if (stripped is not null)
        {
            try
            {
                long written;
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
                {
                    await client!.DownloadFileAsync(doc, fs, stripped).ConfigureAwait(false);
                    written = fs.Length;
                }
                if (written > 0)
                    return (FinalizeTempFile(tmpPath, diskPath), false, "");
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        return (null, refError, lastErr);
    }

    public async Task<string?> DownloadDocumentThumbFileAsync(
        long docId,
        long chatId = 0,
        int messageId = 0,
        bool forceRedownload = false,
        CancellationToken ct = default)
    {
        string diskPath = Path.Combine(photoCacheDir, $"d_{unchecked((ulong)docId):x}.bin");
        if (!forceRedownload && HasCachedFile(diskPath))
            return diskPath;

        if (State != LoginState.Connected || client is null)
            return null;

        Document? doc = null;
        if (!messageDocumentsById.TryGetValue(docId, out doc))
            pickerDocumentsById.TryGetValue(docId, out doc);

        if (doc is null && chatId != 0 && messageId > 0)
            doc = await RefreshDocumentFromMessageAsync(chatId, messageId, docId, ct).ConfigureAwait(false);

        if (doc is null)
        {
            Console.WriteLine($"[DocThumb] missing doc={docId} chat={chatId} msg={messageId}");
            return null;
        }

        await photoSemaphore.WaitAsync(ct).ConfigureAwait(false);
        string tmpPath = MakeShortTempPath(photoCacheDir);
        try
        {
            if (!forceRedownload && HasCachedFile(diskPath))
                return diskPath;

            var (path, refError, lastErr) = await TryDownloadDocThumbToFileAsync(doc, tmpPath, diskPath, allowLargeDirect: true, ct)
                .ConfigureAwait(false);
            if (path is not null)
                return path;

            if (refError && chatId != 0 && messageId > 0)
            {
                Document? fresh = await RefreshDocumentFromMessageAsync(chatId, messageId, docId, ct).ConfigureAwait(false);
                if (fresh is not null)
                {
                    (path, _, lastErr) = await TryDownloadDocThumbToFileAsync(fresh, tmpPath, diskPath, allowLargeDirect: true, ct)
                        .ConfigureAwait(false);
                    if (path is not null)
                        return path;
                }
            }

            Console.WriteLine($"[DocThumb] fail doc={docId} mime={doc.mime_type} thumbs={doc.thumbs?.Length ?? 0} err={lastErr}");
            return null;
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
        finally
        {
            photoSemaphore.Release();
        }
    }

    public async Task<string?> DownloadPickerThumbFileAsync(long docId, CancellationToken ct = default)
    {
        string diskPath = Path.Combine(photoCacheDir, $"d_{unchecked((ulong)docId):x}.bin");
        if (HasCachedFile(diskPath))
            return diskPath;

        Document? doc = null;
        if (!pickerDocumentsById.TryGetValue(docId, out doc))
            messageDocumentsById.TryGetValue(docId, out doc);
        if (State != LoginState.Connected || client is null || doc is null)
            return null;

        await photoSemaphore.WaitAsync(ct).ConfigureAwait(false);
        string tmpPath = MakeShortTempPath(photoCacheDir);
        try
        {
            if (HasCachedFile(diskPath))
                return diskPath;

            var (path, _, lastErr) = await TryDownloadDocThumbToFileAsync(doc, tmpPath, diskPath, allowLargeDirect: false, ct)
                .ConfigureAwait(false);
            if (path is null)
                Console.WriteLine($"[PickerThumb] fail doc={docId} mime={doc.mime_type} thumbs={doc.thumbs?.Length ?? 0} err={lastErr}");
            return path;
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
        finally
        {
            photoSemaphore.Release();
        }
    }

    static PickerMediaItem ToPickerMediaItem(Document doc, bool isGif)
    {
        DocumentAttribute[] attrs = doc.attributes ?? Array.Empty<DocumentAttribute>();
        string altLabel = "";
        var st = attrs.OfType<DocumentAttributeSticker>().FirstOrDefault();
        if (st is not null && !string.IsNullOrWhiteSpace(st.alt))
            altLabel = FormatReactionLabel(st.alt);

        bool isAnimatedSticker = !isGif
            && (string.Equals(doc.mime_type, "application/x-tgsticker", StringComparison.OrdinalIgnoreCase)
                || string.Equals(doc.mime_type, "video/webm", StringComparison.OrdinalIgnoreCase));

        return new PickerMediaItem
        {
            DocumentId = doc.id,
            AltLabel = altLabel,
            IsGif = isGif,
            IsAnimatedSticker = isAnimatedSticker,
        };
    }

    public async Task<List<StickerPackInfo>> GetInstalledStickerPacksAsync(CancellationToken ct = default)
    {
        var packs = new List<StickerPackInfo>
        {
            new() { Id = 0, Title = Loc.T("Недавние", "Recent"), IsRecent = true },
        };

        if (State != LoginState.Connected || client is null)
            return packs;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_AllStickers? res = await client.Messages_GetAllStickers(0).ConfigureAwait(false);
            if (res is { sets: not null } all)
            {
                foreach (StickerSet s in all.sets)
                {
                    if (packs.Count >= 25)
                        break;
                    if (s.flags.HasFlag(StickerSet.Flags.masks) || s.flags.HasFlag(StickerSet.Flags.emojis))
                        continue;
                    packs.Add(new StickerPackInfo
                    {
                        Id = s.id,
                        AccessHash = s.access_hash,
                        Title = TextSanitizer.CleanName(s.title, fallback: "Pack"),
                        Count = s.count,
                        IsRecent = false,
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        return packs;
    }

    public async Task<List<PickerMediaItem>> GetRecentStickersAsync(CancellationToken ct = default)
    {
        var items = new List<PickerMediaItem>();
        if (State != LoginState.Connected || client is null)
            return items;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_RecentStickers? res = await client.Messages_GetRecentStickers(0, false).ConfigureAwait(false);
            if (res is { stickers: not null } recent)
            {
                for (int i = 0; i < recent.stickers.Length && items.Count < 40; i++)
                {
                    if (recent.stickers[i] is Document doc)
                    {
                        pickerDocumentsById[doc.id] = doc;
                        items.Add(ToPickerMediaItem(doc, isGif: false));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        return items;
    }

    public async Task<List<PickerMediaItem>> GetStickerPackItemsAsync(long setId, long accessHash, CancellationToken ct = default)
    {
        var items = new List<PickerMediaItem>();
        if (State != LoginState.Connected || client is null || setId == 0)
            return items;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_StickerSet? res = await client.Messages_GetStickerSet(
                new InputStickerSetID { id = setId, access_hash = accessHash }, 0).ConfigureAwait(false);
            if (res is { documents: not null } set)
            {
                for (int i = 0; i < set.documents.Length && items.Count < 60; i++)
                {
                    if (set.documents[i] is Document doc)
                    {
                        pickerDocumentsById[doc.id] = doc;
                        items.Add(ToPickerMediaItem(doc, isGif: false));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        return items;
    }

    public async Task<List<PickerMediaItem>> GetSavedGifsAsync(CancellationToken ct = default)
    {
        var items = new List<PickerMediaItem>();
        if (State != LoginState.Connected || client is null)
            return items;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_SavedGifs? res = await client.Messages_GetSavedGifs(0).ConfigureAwait(false);
            if (res is { gifs: not null } saved)
            {
                for (int i = 0; i < saved.gifs.Length && items.Count < 40; i++)
                {
                    if (saved.gifs[i] is Document doc)
                    {
                        pickerDocumentsById[doc.id] = doc;
                        items.Add(ToPickerMediaItem(doc, isGif: true));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        return items;
    }

    public async Task<MessageItem?> SendLocalFileAsync(
        long chatId,
        string filePath,
        string? caption = null,
        int replyToMsgId = 0,
        Action<long, long>? onProgress = null,
        CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
        {
            LastError = Loc.T("Нет активного подключения к Telegram.", "No active Telegram connection.");
            return null;
        }

        if (!CanSendMessages(chatId))
        {
            LastError = Loc.T("Нет прав отправлять сообщения в этом чате.", "You don't have permission to send messages here.");
            return null;
        }

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            LastError = Loc.T("Файл не найден.", "File not found.");
            return null;
        }

        long fileSize;
        try { fileSize = new FileInfo(filePath).Length; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }

        if (fileSize <= 0)
        {
            LastError = Loc.T("Файл пуст.", "File is empty.");
            return null;
        }

        if (fileSize > MaxUploadBytes)
        {
            LastError = Loc.T("Файл слишком большой (> 512 МБ).", "File is too large (> 512 MB).");
            return null;
        }

        string fileName = Path.GetFileName(filePath);
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = "file.bin";

        var (kind, mime) = FileBrowserOverlay.ClassifyAttachment(filePath);

        try
        {
            ct.ThrowIfCancellationRequested();
            InputFileBase uploaded;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096))
                uploaded = await client.UploadFileAsync(fs, fileName, (t, tot) => onProgress?.Invoke(t, tot)).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            string cleanCaption = caption ?? "";
            Message sent;

            if (kind == AttachmentKind.Photo)
            {
                try
                {
                    sent = await client.SendMessageAsync(
                        peer,
                        cleanCaption,
                        media: new InputMediaUploadedPhoto { file = uploaded },
                        reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
                }
                catch (RpcException rex) when (
                    rex.Message.Contains("PHOTO_INVALID", StringComparison.OrdinalIgnoreCase)
                    || rex.Message.Contains("IMAGE_PROCESS_FAILED", StringComparison.OrdinalIgnoreCase))
                {
                    var docMedia = new InputMediaUploadedDocument
                    {
                        file = uploaded,
                        mime_type = mime,
                        attributes = new DocumentAttribute[]
                        {
                            new DocumentAttributeFilename { file_name = fileName },
                        },
                    };
                    sent = await client.SendMessageAsync(peer, cleanCaption, media: docMedia, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
                }
            }
            else if (kind == AttachmentKind.Video)
            {
                var videoMedia = new InputMediaUploadedDocument
                {
                    file = uploaded,
                    mime_type = mime,
                    attributes = new DocumentAttribute[]
                    {
                        new DocumentAttributeVideo { flags = DocumentAttributeVideo.Flags.supports_streaming },
                        new DocumentAttributeFilename { file_name = fileName },
                    },
                };
                sent = await client.SendMessageAsync(peer, cleanCaption, media: videoMedia, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            }
            else
            {
                var fileMedia = new InputMediaUploadedDocument
                {
                    file = uploaded,
                    mime_type = mime,
                    attributes = new DocumentAttribute[]
                    {
                        new DocumentAttributeFilename { file_name = fileName },
                    },
                };
                sent = await client.SendMessageAsync(peer, cleanCaption, media: fileMedia, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            }

            LastError = "";
            return MapMessage(sent, null, chatId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = Loc.T($"Ошибка отправки файла: {ex.Message}", $"Upload failed: {ex.Message}");
            return null;
        }
    }

    public async Task<MessageItem?> SendDocumentMediaAsync(long chatId, long docId, int replyToMsgId = 0, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
        {
            LastError = Loc.T("Нет активного подключения к Telegram.", "No active Telegram connection.");
            return null;
        }

        if (!CanSendMessages(chatId))
        {
            LastError = Loc.T("Нет прав отправлять сообщения в этом чате.", "You don't have permission to send messages here.");
            return null;
        }

        Document? doc = null;
        if (!pickerDocumentsById.TryGetValue(docId, out doc))
            messageDocumentsById.TryGetValue(docId, out doc);
        if (doc is null)
        {
            LastError = Loc.T("Медиафайл недоступен.", "Media file unavailable.");
            return null;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var media = new InputMediaDocument
            {
                id = new InputDocument
                {
                    id = doc.id,
                    access_hash = doc.access_hash,
                    file_reference = doc.file_reference,
                },
            };
            Message sent = await client.SendMessageAsync(peer, "", media: media, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            LastError = "";
            return MapMessage(sent, null, chatId);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    public async Task<string?> DownloadDocumentToFileAsync(long docId, string extension, CancellationToken ct = default)
    {
        string safeExt = extension.TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(safeExt))
            safeExt = "bin";

        if (safeExt.Length > 6)
            safeExt = safeExt[..6];

        string targetPath = Path.Combine(mediaCacheDir, $"m_{unchecked((ulong)docId):x}.{safeExt}");
        try
        {
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
                return targetPath;
        }
        catch
        {
        }

        if (State != LoginState.Connected || client is null || !messageDocumentsById.TryGetValue(docId, out Document? doc))
        {
            LastError = Loc.T("Медиафайл недоступен.", "Media file unavailable.");
            return null;
        }

        if (doc.size > MaxDownloadBytes)
        {
            LastError = Loc.T("Файл слишком большой (> 15 МБ).", "File is too large (> 15 MB).");
            return null;
        }

        await docSemaphore.WaitAsync(ct).ConfigureAwait(false);
        string tmpPath = MakeShortTempPath(mediaCacheDir);
        try
        {
            Directory.CreateDirectory(mediaCacheDir);
            if (File.Exists(tmpPath))
                File.Delete(tmpPath);

            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096))
                await client.DownloadFileAsync(doc, fs).ConfigureAwait(false);

            if (File.Exists(targetPath))
                File.Delete(targetPath);
            File.Move(tmpPath, targetPath);
            LastError = "";
            return targetPath;
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            LastError = Loc.T($"Ошибка загрузки медиа: {ex.Message}", $"Media download error: {ex.Message}");
            return null;
        }
        finally
        {
            docSemaphore.Release();
        }
    }

    static PhotoSizeBase? PickPhotoSize(Photo photo, bool fullSize)
    {
        if (photo.sizes is null || photo.sizes.Length == 0)
            return null;

        var concrete = photo.sizes.OfType<PhotoSize>().OrderBy(s => s.w).ToList();
        if (concrete.Count == 0)
            return null;

        if (!fullSize)
            return concrete.FirstOrDefault(s => s.w >= 420) ?? concrete[^1];

        return concrete.LastOrDefault(s => s.w <= 1280) ?? concrete[^1];
    }

    static List<TextEntitySpan>? MapTextEntities(string? rawText, string cleanText, MessageEntity[]? entities)
    {
        if (entities is null || entities.Length == 0 || string.IsNullOrEmpty(rawText) || string.IsNullOrEmpty(cleanText))
            return null;

        int leadingTrim = 0;
        while (leadingTrim < rawText.Length && char.IsWhiteSpace(rawText[leadingTrim]))
            leadingTrim++;

        var list = new List<TextEntitySpan>();
        for (int i = 0; i < entities.Length; i++)
        {
            MessageEntity ent = entities[i];
            if (ent.length <= 0)
                continue;

            TextEntityKind? kind = ent switch
            {
                MessageEntityBold => TextEntityKind.Bold,
                MessageEntityItalic => TextEntityKind.Italic,
                MessageEntityCode => TextEntityKind.Code,
                MessageEntityPre => TextEntityKind.Pre,
                MessageEntityUnderline => TextEntityKind.Underline,
                MessageEntityStrike => TextEntityKind.Strike,
                MessageEntityBlockquote => TextEntityKind.Blockquote,
                MessageEntitySpoiler => TextEntityKind.Spoiler,
                MessageEntityMention => TextEntityKind.Mention,
                MessageEntityUrl => TextEntityKind.Url,
                MessageEntityTextUrl => TextEntityKind.TextUrl,
                _ => null,
            };
            if (kind is null)
                continue;

            int rawStart = Math.Clamp(ent.offset, 0, rawText.Length);
            int rawEnd = Math.Clamp(ent.offset + ent.length, rawStart, rawText.Length);
            int start = rawStart - leadingTrim;
            int end = rawEnd - leadingTrim;
            if (rawText.IndexOf('\r') >= 0)
            {
                int crBeforeStart = 0;
                for (int k = 0; k < rawStart; k++)
                    if (rawText[k] == '\r') crBeforeStart++;
                int crBeforeEnd = crBeforeStart;
                for (int k = rawStart; k < rawEnd; k++)
                    if (rawText[k] == '\r') crBeforeEnd++;
                start -= crBeforeStart;
                end -= crBeforeEnd;
            }

            start = Math.Clamp(start, 0, cleanText.Length);
            end = Math.Clamp(end, start, cleanText.Length);
            if (end <= start)
                continue;

            string url = ent is MessageEntityTextUrl tu ? (tu.url ?? "") : "";
            list.Add(new TextEntitySpan
            {
                Offset = start,
                Length = end - start,
                Kind = kind.Value,
                Url = url,
            });
        }

        return list.Count > 0 ? list : null;
    }

    public async Task<ChatItem?> ResolveUsernameAsync(string username, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null || string.IsNullOrWhiteSpace(username))
            return null;

        string clean = username.Trim();
        if (clean.StartsWith("https://t.me/", StringComparison.OrdinalIgnoreCase))
            clean = clean["https://t.me/".Length..];
        else if (clean.StartsWith("http://t.me/", StringComparison.OrdinalIgnoreCase))
            clean = clean["http://t.me/".Length..];
        else if (clean.StartsWith("t.me/", StringComparison.OrdinalIgnoreCase))
            clean = clean["t.me/".Length..];
        clean = clean.TrimStart('@');
        int slash = clean.IndexOfAny(new[] { '/', '?' });
        if (slash >= 0)
            clean = clean[..slash];
        if (string.IsNullOrWhiteSpace(clean) || clean.StartsWith('+'))
            return null;

        try
        {
            ct.ThrowIfCancellationRequested();
            Contacts_ResolvedPeer resolved = await client.Contacts_ResolveUsername(clean).ConfigureAwait(false);
            IngestUsersAndChats(resolved.users, resolved.chats);

            IPeerInfo? info = resolved.UserOrChat;
            if (info is null || resolved.peer is null)
                return null;

            long id = resolved.peer.ID;
            peersById[id] = info.ToInputPeer();
            peerInfosById[id] = info;

            string title = info switch
            {
                User u => TextSanitizer.CleanName(FormatUserName(u), u.username, $"@{clean}"),
                ChatBase c => TextSanitizer.CleanName(c.Title, fallback: $"@{clean}"),
                _ => $"@{clean}",
            };

            bool isUser = false, isContact = false, isBot = false, isGroup = false, isChannel = false, hasPhoto = false;
            long photoId = 0;
            int members = 0;
            string subtitle = $"@{clean}";

            switch (info)
            {
                case User u:
                    isUser = true;
                    isContact = u.flags.HasFlag(User.Flags.contact);
                    isBot = u.flags.HasFlag(User.Flags.bot);
                    if (u.photo is UserProfilePhoto up) { hasPhoto = true; photoId = up.photo_id; }
                    break;
                case Channel ch:
                    isChannel = ch.IsChannel;
                    isGroup = !ch.IsChannel;
                    members = ch.participants_count;
                    if (ch.photo is ChatPhoto cp) { hasPhoto = true; photoId = cp.photo_id; }
                    if (members > 0)
                        subtitle = $"@{clean} · {FormatMembersSubtitle(members, 0, isChannel)}";
                    break;
                case Chat c:
                    isGroup = true;
                    members = c.participants_count;
                    if (c.photo is ChatPhoto cp2) { hasPhoto = true; photoId = cp2.photo_id; }
                    if (members > 0)
                        subtitle = FormatMembersSubtitle(members, 0, false);
                    break;
            }

            return new ChatItem
            {
                Id = id,
                Title = title,
                Subtitle = subtitle,
                LastMessage = subtitle,
                Initials = TextSanitizer.BuildInitials(title),
                AccentHex = AvatarColorFor(id),
                IsUser = isUser,
                IsContact = isContact,
                IsBot = isBot,
                IsGroup = isGroup,
                IsChannel = isChannel,
                HasPhoto = hasPhoto,
                PhotoId = photoId,
                ParticipantsCount = members,
                CanSendMessages = ComputeCanSendMessages(info),
                IsNotMember = ComputeIsNotMember(info),
                IsForum = info is Channel fch1 && fch1.flags.HasFlag(Channel.Flags.forum),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    public async Task<List<ChatItem>> SearchGlobalChatsAsync(string query, int limit = 15, CancellationToken ct = default)
    {
        var results = new List<ChatItem>();
        if (State != LoginState.Connected || client is null || string.IsNullOrWhiteSpace(query))
            return results;

        try
        {
            ct.ThrowIfCancellationRequested();
            Contacts_Found found = await client.Contacts_Search(query.Trim(), limit: limit).ConfigureAwait(false);
            IngestUsersAndChats(found.users, found.chats);

            var seen = new HashSet<long>();
            void AddPeers(Peer[]? peers)
            {
                if (peers is null)
                    return;
                foreach (Peer p in peers)
                {
                    if (!seen.Add(p.ID))
                        continue;
                    IPeerInfo? info = found.UserOrChat(p);
                    if (info is null)
                        continue;

                    peersById[p.ID] = info.ToInputPeer();
                    peerInfosById[p.ID] = info;

                    string title = info switch
                    {
                        User u => TextSanitizer.CleanName(FormatUserName(u), u.username, Loc.T($"Чат {p.ID}", $"Chat {p.ID}")),
                        ChatBase c => TextSanitizer.CleanName(c.Title, fallback: Loc.T($"Чат {p.ID}", $"Chat {p.ID}")),
                        _ => Loc.T($"Чат {p.ID}", $"Chat {p.ID}"),
                    };

                    bool isUser = false, isContact = false, isBot = false, isGroup = false, isChannel = false;
                    bool hasPhoto = false;
                    long photoId = 0;
                    int members = 0;
                    string subtitle = Loc.T("Глобальный поиск", "Global search");

                    switch (info)
                    {
                        case User u:
                            isUser = true;
                            isContact = u.flags.HasFlag(User.Flags.contact);
                            isBot = u.flags.HasFlag(User.Flags.bot);
                            if (u.photo is UserProfilePhoto up) { hasPhoto = true; photoId = up.photo_id; }
                            subtitle = !string.IsNullOrWhiteSpace(u.username) ? $"@{u.username} · {Loc.T("Глобальный поиск", "Global search")}" : Loc.T("Глобальный поиск", "Global search");
                            break;
                        case Channel ch:
                            isChannel = ch.IsChannel;
                            isGroup = !ch.IsChannel;
                            members = ch.participants_count;
                            if (ch.photo is ChatPhoto cp) { hasPhoto = true; photoId = cp.photo_id; }
                            string chSub = members > 0 ? FormatMembersSubtitle(members, 0, isChannel) : (isChannel ? Loc.T("Канал", "Channel") : Loc.T("Супергруппа", "Supergroup"));
                            subtitle = !string.IsNullOrWhiteSpace(ch.username) ? $"@{ch.username} · {chSub}" : chSub;
                            break;
                        case Chat c:
                            isGroup = true;
                            members = c.participants_count;
                            if (c.photo is ChatPhoto cp2) { hasPhoto = true; photoId = cp2.photo_id; }
                            subtitle = members > 0 ? FormatMembersSubtitle(members, 0, false) : Loc.T("Группа", "Group");
                            break;
                    }

                    results.Add(new ChatItem
                    {
                        Id = p.ID,
                        Title = title,
                        Subtitle = subtitle,
                        LastMessage = subtitle,
                        Initials = TextSanitizer.BuildInitials(title),
                        AccentHex = AvatarColorFor(p.ID),
                        IsUser = isUser,
                        IsContact = isContact,
                        IsBot = isBot,
                        IsGroup = isGroup,
                        IsChannel = isChannel,
                        HasPhoto = hasPhoto,
                        PhotoId = photoId,
                        ParticipantsCount = members,
                        CanSendMessages = ComputeCanSendMessages(info),
                        IsNotMember = ComputeIsNotMember(info),
                        IsForum = info is Channel fch2 && fch2.flags.HasFlag(Channel.Flags.forum),
                    });
                }
            }

            AddPeers(found.my_results);
            AddPeers(found.results);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        return results;
    }

    public async Task<List<ForumTopicItem>> GetForumTopicsAsync(long chatId, int limit = 40, CancellationToken ct = default)
    {
        var result = new List<ForumTopicItem>();
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return result;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_ForumTopics res = await client.Messages_GetForumTopics(peer, default, 0, 0, limit).ConfigureAwait(false);
            IngestUsersAndChats(res.users, res.chats);

            var msgById = new Dictionary<int, Message>();
            if (res.messages is not null)
            {
                foreach (MessageBase mb in res.messages)
                {
                    if (mb is Message m)
                        msgById[m.ID] = m;
                }
            }

            if (res.topics is not null)
            {
                foreach (ForumTopicBase tb in res.topics)
                {
                    if (tb is not ForumTopic ft)
                        continue;

                    string preview = "";
                    string time = "";
                    if (msgById.TryGetValue(ft.top_message, out Message? topMsg))
                    {
                        preview = TextSanitizer.Clean(BuildPreviewText(topMsg)).Replace('\n', ' ');
                        if (preview.Length > 48)
                            preview = preview[..48] + "...";
                        DateTime localTop = topMsg.date.ToLocalTime();
                        time = localTop.Date == DateTime.Today ? localTop.ToString("HH:mm") : localTop.ToString("dd.MM");
                    }

                    result.Add(new ForumTopicItem
                    {
                        Id = ft.id,
                        Title = TextSanitizer.CleanName(ft.title, fallback: $"#{ft.id}"),
                        UnreadCount = ft.unread_count,
                        IsPinned = ft.flags.HasFlag(ForumTopic.Flags.pinned),
                        IsClosed = ft.flags.HasFlag(ForumTopic.Flags.closed),
                        LastMessage = preview,
                        Time = time,
                    });
                }
            }

            result.Sort((a, b) =>
            {
                if (a.IsPinned != b.IsPinned)
                    return a.IsPinned ? -1 : 1;
                return 0;
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return result;
    }

    public async Task<List<MessageItem>> GetTopicMessagesAsync(long chatId, int topicId, int offsetId = 0, int limit = 20, CancellationToken ct = default)
    {
        var items = new List<MessageItem>();
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return items;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_MessagesBase res = await client.Messages_GetReplies(peer, topicId, offset_id: offsetId, limit: limit).ConfigureAwait(false);
            IngestMessagesResult(res);

            var pageLookup = new Dictionary<int, Message>();
            if (res.Messages is not null)
            {
                foreach (MessageBase mb in res.Messages)
                {
                    if (mb is Message m)
                        pageLookup[m.ID] = m;
                }

                for (int i = res.Messages.Length - 1; i >= 0; i--)
                {
                    if (res.Messages[i] is Message m)
                        items.Add(MapMessage(m, pageLookup, chatId, repliesResolved: true));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return items;
    }

    public async Task<List<MessageItem>> GetSharedMediaAsync(long chatId, SharedMediaTab tab, int offsetId = 0, int limit = 25, CancellationToken ct = default)
    {
        var items = new List<MessageItem>();
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return items;

        MessagesFilter filter = tab switch
        {
            SharedMediaTab.Photos => new InputMessagesFilterPhotos(),
            SharedMediaTab.Videos => new InputMessagesFilterVideo(),
            SharedMediaTab.Audio => new InputMessagesFilterMusic(),
            SharedMediaTab.Links => new InputMessagesFilterUrl(),
            _ => new InputMessagesFilterDocument(),
        };

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_MessagesBase res = await client.Messages_Search(peer, "", filter, offset_id: offsetId, limit: limit)
                .ConfigureAwait(false);
            IngestMessagesResult(res);
            if (res.Messages is not null)
            {
                foreach (MessageBase mb in res.Messages)
                {
                    if (mb is Message m)
                        items.Add(MapMessage(m, null, chatId));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return items;
    }

    public async Task<List<MessageItem>> SearchMessagesInChatAsync(long chatId, string query, int limit = 25, CancellationToken ct = default)
    {
        var items = new List<MessageItem>();
        if (State != LoginState.Connected || client is null || string.IsNullOrWhiteSpace(query) || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return items;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_MessagesBase res = await client.Messages_Search(peer, query.Trim(), null, limit: limit)
                .ConfigureAwait(false);
            IngestMessagesResult(res);
            if (res.Messages is not null)
            {
                foreach (MessageBase mb in res.Messages)
                {
                    if (mb is Message m)
                        items.Add(MapMessage(m, null, chatId));
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return items;
    }

    public async Task<List<MessageItem>> GetMessagesAroundAsync(long chatId, int targetMsgId, int halfWindow = 12, CancellationToken ct = default)
    {
        var items = new List<MessageItem>();
        if (State != LoginState.Connected || client is null || targetMsgId <= 0 || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return items;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_MessagesBase history = await client.Messages_GetHistory(
                peer,
                offset_id: targetMsgId,
                add_offset: -halfWindow,
                limit: halfWindow * 2 + 1).ConfigureAwait(false);
            IngestMessagesResult(history);

            var pageLookup = new Dictionary<int, Message>();
            foreach (MessageBase mb in history.Messages)
            {
                if (mb is Message msg)
                    pageLookup[msg.ID] = msg;
            }

            await FillMissingReplyPreviewsAsync(chatId, history.Messages, pageLookup, skipMsgId: 0, ct).ConfigureAwait(false);

            foreach (MessageBase mb in history.Messages.Reverse())
            {
                if (mb is Message m)
                    items.Add(MapMessage(m, pageLookup, chatId, repliesResolved: true));
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return CollapsePhotoAlbums(items);
    }

    public async Task<List<MessageItem>> GetMessagesNewerAsync(long chatId, int afterMsgId, int limit = 25, CancellationToken ct = default)
    {
        var items = new List<MessageItem>();
        if (State != LoginState.Connected || client is null || afterMsgId <= 0 || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return items;

        try
        {
            int currentAfterId = afterMsgId;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Messages_MessagesBase history = await client.Messages_GetHistory(
                    peer,
                    offset_id: currentAfterId,
                    add_offset: -limit,
                    limit: limit).ConfigureAwait(false);
                IngestMessagesResult(history);

                if (history.Messages.Length == 0)
                    break;

                var pageLookup = new Dictionary<int, Message>();
                int maxRawId = currentAfterId;
                foreach (MessageBase mb in history.Messages)
                {
                    if (mb.ID > maxRawId)
                        maxRawId = mb.ID;
                    if (mb is Message msg)
                        pageLookup[msg.ID] = msg;
                }

                await FillMissingReplyPreviewsAsync(chatId, history.Messages, pageLookup, skipMsgId: 0, ct).ConfigureAwait(false);

                foreach (MessageBase mb in history.Messages.Reverse())
                {
                    if (mb is Message m && m.ID > currentAfterId)
                        items.Add(MapMessage(m, pageLookup, chatId, repliesResolved: true));
                }

                if (items.Count > 0 || maxRawId <= currentAfterId)
                    break;

                currentAfterId = maxRawId;
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return CollapsePhotoAlbums(items);
    }

    public static bool IsAlbumMedia(MessageItem m) =>
        (m.HasPhotoMedia && m.PhotoMediaId != 0)
        || ((m.MediaKind == MediaKind.Video || m.MediaKind == MediaKind.Gif) && m.DocumentId != 0);

    public static string FormatAlbumBadge(IReadOnlyList<MessageItem> album)
    {
        int photos = 0;
        int videos = 0;
        for (int i = 0; i < album.Count; i++)
        {
            if (album[i].MediaKind == MediaKind.Photo)
                photos++;
            else if (album[i].MediaKind == MediaKind.Video || album[i].MediaKind == MediaKind.Gif)
                videos++;
        }

        if (videos > 0 && photos == 0)
            return Loc.T($"Альбом ({videos} видео)", $"Album ({videos} videos)");
        if (photos > 0 && videos == 0)
            return Loc.T($"Альбом ({photos} фото)", $"Album ({photos} photos)");
        return Loc.T($"Альбом ({album.Count} медиа)", $"Album ({album.Count} media)");
    }

    public static List<MessageItem> CollapsePhotoAlbums(List<MessageItem> raw)
    {
        if (raw.Count < 2)
            return raw;

        var result = new List<MessageItem>(raw.Count);
        int i = 0;
        while (i < raw.Count)
        {
            MessageItem cur = raw[i];
            if (cur.GroupedId == 0 || !IsAlbumMedia(cur))
            {
                result.Add(cur);
                i++;
                continue;
            }

            int j = i + 1;
            while (j < raw.Count
                && raw[j].GroupedId == cur.GroupedId
                && IsAlbumMedia(raw[j]))
            {
                j++;
            }

            if (j - i >= 2)
            {
                var group = new List<MessageItem>(j - i);
                string caption = "";
                for (int k = i; k < j; k++)
                {
                    group.Add(raw[k]);
                    if (string.IsNullOrWhiteSpace(caption) && !string.IsNullOrWhiteSpace(raw[k].Text))
                        caption = raw[k].Text;
                    if (raw[k].HasComments)
                        cur.HasComments = true;
                    if (raw[k].RepliesCount > cur.RepliesCount)
                        cur.RepliesCount = raw[k].RepliesCount;
                    if (raw[k].Views > cur.Views)
                        cur.Views = raw[k].Views;
                    if (cur.Reactions is null && raw[k].Reactions is not null)
                        cur.Reactions = raw[k].Reactions;
                    if (cur.InlineButtons is null && raw[k].InlineButtons is not null)
                        cur.InlineButtons = raw[k].InlineButtons;
                    if (string.IsNullOrWhiteSpace(cur.ForwardedFrom) && !string.IsNullOrWhiteSpace(raw[k].ForwardedFrom))
                        cur.ForwardedFrom = raw[k].ForwardedFrom;
                }
                cur.AlbumItems = group;
                cur.Text = caption;
                cur.MediaBadge = FormatAlbumBadge(group);
            }

            result.Add(cur);
            i = j;
        }
        return result;
    }

    public async Task<List<MessageItem>> GetMessagesAsync(long chatId, int offsetId = 0, int limit = 35, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return new List<MessageItem>();

        try
        {
            var items = new List<MessageItem>();
            int currentOffsetId = offsetId;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                Messages_MessagesBase history = await client.Messages_GetHistory(peer, offset_id: currentOffsetId, limit: limit).ConfigureAwait(false);

                // CRITICAL: Ingest message senders from both Messages_Messages and Messages_ChannelMessages (supergroups/channels)!
                IngestMessagesResult(history);

                if (history.Messages.Length == 0)
                    break;

                var pageLookup = new Dictionary<int, Message>();
                int minRawId = int.MaxValue;
                foreach (MessageBase mb in history.Messages)
                {
                    if (mb.ID > 0 && mb.ID < minRawId)
                        minRawId = mb.ID;
                    if (mb is Message msg)
                        pageLookup[msg.ID] = msg;
                }

                await FillMissingReplyPreviewsAsync(chatId, history.Messages, pageLookup, skipMsgId: 0, ct).ConfigureAwait(false);

                foreach (MessageBase msgBase in history.Messages.Reverse())
                {
                    if (msgBase is not Message m)
                        continue;
                    if (offsetId > 0 && m.ID >= currentOffsetId)
                        continue;

                    items.Add(MapMessage(m, pageLookup, chatId, repliesResolved: true));
                }

                if (items.Count > 0 || minRawId == int.MaxValue || minRawId <= 1 || (currentOffsetId > 0 && minRawId >= currentOffsetId))
                    break;

                currentOffsetId = minRawId;
            }

            return CollapsePhotoAlbums(items);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return new List<MessageItem>();
        }
    }

    async Task FillMissingReplyPreviewsAsync(
        long chatId,
        IEnumerable<MessageBase> rawMessages,
        Dictionary<int, Message> pageLookup,
        int skipMsgId = 0,
        CancellationToken ct = default)
    {
        if (client is null || State != LoginState.Connected)
            return;

        var missing = new List<int>();
        var seen = new HashSet<int>();
        foreach (MessageBase mb in rawMessages)
        {
            if (mb is not Message m || m.reply_to is not MessageReplyHeader rh || rh.reply_to_msg_id <= 0)
                continue;
            int id = rh.reply_to_msg_id;
            if (id == skipMsgId || pageLookup.ContainsKey(id) || !seen.Add(id))
                continue;
            if (rh.reply_to_peer_id is not null && rh.reply_to_peer_id.ID != chatId)
                continue;
            missing.Add(id);
        }

        if (missing.Count == 0)
            return;

        for (int offset = 0; offset < missing.Count; offset += 25)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(25, missing.Count - offset);
            var inputIds = new InputMessage[count];
            for (int i = 0; i < count; i++)
                inputIds[i] = new InputMessageID { id = missing[offset + i] };

            try
            {
                Messages_MessagesBase res = await FetchMessagesByIdAsync(chatId, inputIds).ConfigureAwait(false);
                IngestMessagesResult(res);
                foreach (MessageBase mb in res.Messages)
                {
                    if (mb is Message found)
                        pageLookup[found.ID] = found;
                }
            }
            catch
            {
                // Keep history loading resilient even if reply lookup fails.
            }
        }
    }

    Task<Messages_MessagesBase> FetchMessagesByIdAsync(long chatId, InputMessage[] inputIds)
    {
        if (chatsById.TryGetValue(chatId, out ChatBase? cb) && cb is Channel ch)
            return client!.Channels_GetMessages(ch, inputIds);
        if (peersById.TryGetValue(chatId, out InputPeer? ip) && ip is InputPeerChannel ipc)
            return client!.Channels_GetMessages(new InputChannel(ipc.channel_id, ipc.access_hash), inputIds);
        return client!.Messages_GetMessages(inputIds);
    }

    public async Task<(string Sender, string Snippet)?> ResolveReplyPreviewAsync(long chatId, int replyToMsgId, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null || replyToMsgId <= 0)
            return null;

        try
        {
            ct.ThrowIfCancellationRequested();
            var inputIds = new InputMessage[] { new InputMessageID { id = replyToMsgId } };
            Messages_MessagesBase res = await FetchMessagesByIdAsync(chatId, inputIds).ConfigureAwait(false);
            IngestMessagesResult(res);
            foreach (MessageBase mb in res.Messages)
            {
                if (mb is Message target && target.ID == replyToMsgId)
                {
                    string sender = target.flags.HasFlag(Message.Flags.out_)
                        ? Loc.T("Вы", "You")
                        : ResolveSenderName(target.from_id ?? target.peer_id);
                    string snippet = TextSanitizer.Clean(BuildPreviewText(target)).Replace('\n', ' ');
                    return (sender, snippet);
                }
            }

            return ("", Loc.T("Удалённое сообщение", "Deleted message"));
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    MessageItem MapMessage(Message m, Dictionary<int, Message>? pageLookup, long fallbackChatId = 0, bool repliesResolved = false)
    {
        bool isOutgoing = m.flags.HasFlag(Message.Flags.out_);
        long peerId = m.Peer?.ID ?? fallbackChatId;
        bool isRead = isOutgoing && (peerId == AccountUserId
            || (readOutboxMaxByChat.TryGetValue(peerId, out int maxRead) && maxRead > 0 && m.ID <= maxRead));
        Peer? fromPeer = m.from_id ?? m.peer_id;
        long senderId = isOutgoing ? (client?.User?.id ?? 0) : (fromPeer?.ID ?? 0);
        string sender = isOutgoing ? Loc.T("Вы", "You") : ResolveSenderName(fromPeer);
        DateTime localDate = m.date.ToLocalTime();

        var item = new MessageItem
        {
            Id = m.ID,
            SenderId = senderId,
            Sender = sender,
            SenderInitials = TextSanitizer.BuildInitials(sender),
            SenderAccentHex = AvatarColorFor(senderId),
            Text = TextSanitizer.CleanMessageText(m.message),
            LocalDate = localDate,
            Time = localDate.ToString("HH:mm"),
            IsOutgoing = isOutgoing,
            IsRead = isRead,
            GroupedId = m.grouped_id,
            IsEdited = m.flags.HasFlag(Message.Flags.has_edit_date) && m.edit_date != default,
            Views = m.flags.HasFlag(Message.Flags.has_views) ? m.views : 0,
        };

        if (m.fwd_from is MessageFwdHeader fwd)
        {
            string fwdName = !string.IsNullOrWhiteSpace(fwd.from_name)
                ? TextSanitizer.CleanName(fwd.from_name)
                : ResolveSenderName(fwd.from_id);
            item.ForwardedFrom = string.IsNullOrWhiteSpace(fwdName) ? Loc.T("Скрытый автор", "Hidden user") : fwdName;
        }

        if (!isOutgoing && senderId != 0)
        {
            if (usersById.TryGetValue(senderId, out User? senderUser) && senderUser.photo is UserProfilePhoto up)
            {
                item.SenderHasPhoto = true;
                item.SenderPhotoId = up.photo_id;
            }
            else if (chatsById.TryGetValue(senderId, out ChatBase? senderChat) && senderChat.Photo is ChatPhoto cp)
            {
                item.SenderHasPhoto = true;
                item.SenderPhotoId = cp.photo_id;
            }
        }

        if (m.reply_to is MessageReplyHeader rh && rh.reply_to_msg_id > 0)
        {
            bool isExternalReply = rh.reply_to_peer_id is not null && rh.reply_to_peer_id.ID != peerId;
            item.ReplyToMsgId = isExternalReply ? 0 : rh.reply_to_msg_id;
            if (!string.IsNullOrWhiteSpace(rh.quote_text))
                item.ReplySnippet = TextSanitizer.Clean(rh.quote_text).Replace('\n', ' ');

            if (!isExternalReply && pageLookup is not null && pageLookup.TryGetValue(rh.reply_to_msg_id, out Message? target))
            {
                item.ReplySender = target.flags.HasFlag(Message.Flags.out_)
                    ? Loc.T("Вы", "You")
                    : ResolveSenderName(target.from_id ?? target.peer_id);
                if (string.IsNullOrWhiteSpace(item.ReplySnippet))
                    item.ReplySnippet = TextSanitizer.Clean(BuildPreviewText(target)).Replace('\n', ' ');
            }
            else
            {
                if (rh.reply_from is MessageFwdHeader rfw)
                {
                    string replyFromName = !string.IsNullOrWhiteSpace(rfw.from_name)
                        ? TextSanitizer.CleanName(rfw.from_name)
                        : ResolveSenderName(rfw.from_id);
                    if (!string.IsNullOrWhiteSpace(replyFromName))
                        item.ReplySender = replyFromName;
                }

                if (string.IsNullOrWhiteSpace(item.ReplySnippet))
                {
                    string mediaLabel = DescribeMediaShort(rh.reply_media);
                    if (!string.IsNullOrWhiteSpace(mediaLabel))
                        item.ReplySnippet = mediaLabel;
                    else if (isExternalReply)
                        item.ReplySnippet = Loc.T("Сообщение из другого чата", "Message from another chat");
                    else if (repliesResolved)
                        item.ReplySnippet = Loc.T("Удалённое сообщение", "Deleted message");
                    else
                        item.ReplySnippet = Loc.T("Ответ на сообщение", "Reply");
                }
            }
        }

        if (m.media is not null)
            PopulateMediaInfo(m.media, item);

        if (m.replies is MessageReplies mr)
        {
            item.RepliesCount = mr.replies;
            item.HasComments = mr.flags.HasFlag(MessageReplies.Flags.comments);
        }

        item.Reactions = MapReactions(m.reactions);
        item.Entities = MapTextEntities(m.message, item.Text, m.entities);

        if (m.reply_markup is ReplyInlineMarkup rim && rim.rows is { Length: > 0 })
        {
            var rows = new List<List<InlineButtonItem>>();
            foreach (KeyboardInlineButtonRow row in rim.rows)
            {
                if (row.buttons is null || row.buttons.Length == 0)
                    continue;
                var rowItems = new List<InlineButtonItem>();
                foreach (KeyboardInlineButton btn in row.buttons)
                {
                    string label = TextSanitizer.Clean(btn.text);
                    if (string.IsNullOrWhiteSpace(label))
                        label = Loc.T("Кнопка", "Button");

                    InlineButtonItem bi = btn.type switch
                    {
                        InlineButtonTypeCallback cb => new InlineButtonItem
                        {
                            Text = label,
                            Kind = InlineButtonKind.Callback,
                            CallbackData = cb.data,
                        },
                        InlineButtonTypeUrl url => new InlineButtonItem
                        {
                            Text = label,
                            Kind = InlineButtonKind.Url,
                            UrlOrText = url.url ?? "",
                        },
                        InlineButtonTypeWebView wv => new InlineButtonItem
                        {
                            Text = label,
                            Kind = InlineButtonKind.Url,
                            UrlOrText = wv.url ?? "",
                        },
                        InlineButtonTypeCopy cp => new InlineButtonItem
                        {
                            Text = label,
                            Kind = InlineButtonKind.Copy,
                            UrlOrText = cp.copy_text ?? "",
                        },
                        InlineButtonTypeSwitchInline sw => new InlineButtonItem
                        {
                            Text = label,
                            Kind = InlineButtonKind.SwitchInline,
                            UrlOrText = sw.query ?? "",
                        },
                        _ => new InlineButtonItem
                        {
                            Text = label,
                            Kind = InlineButtonKind.Other,
                        },
                    };
                    rowItems.Add(bi);
                }
                if (rowItems.Count > 0)
                    rows.Add(rowItems);
            }
            if (rows.Count > 0)
                item.InlineButtons = rows;
        }

        return item;
    }

    void PopulateMediaInfo(MessageMedia media, MessageItem item)
    {
        switch (media)
        {
            case MessageMediaPhoto { photo: Photo photo }:
                messagePhotosById[photo.id] = photo;
                item.MediaKind = MediaKind.Photo;
                item.HasPhotoMedia = true;
                item.PhotoMediaId = photo.id;
                PhotoSize? best = photo.sizes?.OfType<PhotoSize>().OrderByDescending(s => s.w).FirstOrDefault();
                if (best is not null)
                {
                    item.PhotoWidth = best.w;
                    item.PhotoHeight = best.h;
                }
                item.MediaBadge = Loc.T("Фото", "Photo");
                break;

            case MessageMediaDocument { document: Document doc }:
                messageDocumentsById[doc.id] = doc;
                item.DocumentId = doc.id;
                item.DocumentMime = doc.mime_type ?? "";
                item.DocumentSize = doc.size;
                item.HasDocumentThumb = HasDownloadableOrCachedThumb(doc);
                DescribeDocumentIntoItem(doc, item);
                break;

            case MessageMediaPoll poll:
                item.MediaKind = MediaKind.Poll;
                string q = TextSanitizer.Clean(poll.poll?.question?.text);
                item.MediaBadge = string.IsNullOrWhiteSpace(q) ? Loc.T("Опрос", "Poll") : Loc.T($"Опрос: {q}", $"Poll: {q}");
                item.Poll = MapPoll(poll.poll, poll.results);
                break;

            case MessageMediaGeo:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T("Геопозиция", "Location");
                break;

            case MessageMediaVenue venue:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T($"Место: {TextSanitizer.Clean(venue.title)}", $"Venue: {TextSanitizer.Clean(venue.title)}").TrimEnd(':', ' ');
                break;

            case MessageMediaContact contact:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T($"Контакт: {TextSanitizer.Clean($"{contact.first_name} {contact.last_name}")}", $"Contact: {TextSanitizer.Clean($"{contact.first_name} {contact.last_name}")}").Trim();
                break;

            case MessageMediaDice dice:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = dice.value > 0 ? Loc.T($"Игра: {dice.value}", $"Game: {dice.value}") : Loc.T("Мини-игра", "Mini-game");
                break;

            case MessageMediaStory:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T("История", "Story");
                break;

            case MessageMediaPaidMedia:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T("Платное медиа", "Paid media");
                break;

            case MessageMediaGame game:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T($"Игра: {TextSanitizer.Clean(game.game?.title)}", $"Game: {TextSanitizer.Clean(game.game?.title)}").TrimEnd(':', ' ');
                break;

            case MessageMediaInvoice inv:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T($"Счёт: {TextSanitizer.Clean(inv.title)}", $"Invoice: {TextSanitizer.Clean(inv.title)}").TrimEnd(':', ' ');
                break;

            case MessageMediaWebPage:
                break;

            case MessageMediaUnsupported:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T("Медиа (не поддерживается)", "Unsupported media");
                break;

            default:
                item.MediaKind = MediaKind.Other;
                item.MediaBadge = Loc.T("Медиа", "Media");
                break;
        }
    }

    static PollData? MapPoll(Poll? poll, PollResults? results)
    {
        if (poll is null && results is null)
            return null;

        var data = new PollData
        {
            PollId = poll?.id ?? 0,
            Question = TextSanitizer.Clean(poll?.question?.text),
            IsClosed = poll?.flags.HasFlag(Poll.Flags.closed) ?? false,
            IsQuiz = poll?.flags.HasFlag(Poll.Flags.quiz) ?? false,
            MultipleChoice = poll?.flags.HasFlag(Poll.Flags.multiple_choice) ?? false,
            TotalVoters = results?.total_voters ?? 0,
        };

        var votersByOpt = new Dictionary<string, PollAnswerVoters>(StringComparer.Ordinal);
        if (results?.results is not null)
        {
            foreach (PollAnswerVoters v in results.results)
            {
                if (!string.IsNullOrEmpty(v.option))
                    votersByOpt[v.option] = v;
            }
        }

        if (poll?.answers is not null)
        {
            foreach (PollAnswerBase ab in poll.answers)
            {
                if (ab is not PollAnswer pa)
                    continue;
                votersByOpt.TryGetValue(pa.option ?? "", out PollAnswerVoters? v);
                data.Options.Add(new PollOptionItem
                {
                    Option = pa.option ?? "",
                    Text = TextSanitizer.Clean(pa.text?.text),
                    Voters = v?.voters ?? 0,
                    Chosen = v?.flags.HasFlag(PollAnswerVoters.Flags.chosen) ?? false,
                    Correct = v?.flags.HasFlag(PollAnswerVoters.Flags.correct) ?? false,
                });
            }
        }
        else if (results?.results is not null)
        {
            foreach (PollAnswerVoters v in results.results)
            {
                data.Options.Add(new PollOptionItem
                {
                    Option = v.option ?? "",
                    Voters = v.voters,
                    Chosen = v.flags.HasFlag(PollAnswerVoters.Flags.chosen),
                    Correct = v.flags.HasFlag(PollAnswerVoters.Flags.correct),
                });
            }
        }

        return data;
    }

    public async Task<(long DiscussionChatId, int DiscussionRootMsgId, int TotalCount, List<MessageItem> Comments)> GetPostCommentsAsync(
        long channelId,
        int postMsgId,
        int limit = 30,
        CancellationToken ct = default)
    {
        var comments = new List<MessageItem>();
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(channelId, out InputPeer? peer))
            return (0, 0, 0, comments);

        long discussionChatId = 0;
        int discussionRootMsgId = 0;
        int totalCount = 0;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_DiscussionMessage disc = await client.Messages_GetDiscussionMessage(peer, postMsgId)
                .ConfigureAwait(false);
            IngestUsersAndChats(disc.users, disc.chats);

            if (disc.messages is { Length: > 0 } && disc.messages[0] is Message rootMsg && rootMsg.Peer is not null)
            {
                discussionChatId = rootMsg.Peer.ID;
                discussionRootMsgId = rootMsg.ID;
                IPeerInfo? info = disc.UserOrChat(rootMsg.Peer);
                if (info is not null)
                {
                    peersById[discussionChatId] = info.ToInputPeer();
                    peerInfosById[discussionChatId] = info;
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_MessagesBase rep = await client.Messages_GetReplies(peer, postMsgId, limit: limit)
                .ConfigureAwait(false);
            IngestMessagesResult(rep);
            totalCount = rep.Count;

            var pageLookup = new Dictionary<int, Message>();
            foreach (MessageBase mb in rep.Messages)
            {
                if (mb is Message msg)
                    pageLookup[msg.ID] = msg;
            }

            long fallbackChatId = discussionChatId != 0 ? discussionChatId : channelId;
            await FillMissingReplyPreviewsAsync(fallbackChatId, rep.Messages, pageLookup, skipMsgId: discussionRootMsgId, ct).ConfigureAwait(false);
            foreach (MessageBase mb in rep.Messages.Reverse())
            {
                if (mb is Message m)
                {
                    MessageItem mapped = MapMessage(m, pageLookup, fallbackChatId, repliesResolved: true);
                    if (discussionRootMsgId != 0 && mapped.ReplyToMsgId == discussionRootMsgId)
                    {
                        mapped.ReplyToMsgId = 0;
                        mapped.ReplySender = "";
                        mapped.ReplySnippet = "";
                    }
                    comments.Add(mapped);
                }
            }
        }
        catch (Exception ex)
        {
            if (string.IsNullOrEmpty(LastError))
                LastError = ex.Message;
        }

        List<MessageItem> collapsed = CollapsePhotoAlbums(comments);
        if (totalCount <= 0)
            totalCount = collapsed.Count;
        return (discussionChatId, discussionRootMsgId, totalCount, collapsed);
    }

    public async Task<List<MessageItem>> GetPostCommentsPageAsync(
        long channelId,
        int postMsgId,
        long discussionChatId,
        int discussionRootMsgId,
        int offsetId,
        int limit = 25,
        CancellationToken ct = default)
    {
        var comments = new List<MessageItem>();
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(channelId, out InputPeer? peer))
            return comments;

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_MessagesBase rep = await client.Messages_GetReplies(peer, postMsgId, offset_id: offsetId, limit: limit)
                .ConfigureAwait(false);
            IngestMessagesResult(rep);

            var pageLookup = new Dictionary<int, Message>();
            foreach (MessageBase mb in rep.Messages)
            {
                if (mb is Message msg)
                    pageLookup[msg.ID] = msg;
            }

            long fallbackChatId = discussionChatId != 0 ? discussionChatId : channelId;
            await FillMissingReplyPreviewsAsync(fallbackChatId, rep.Messages, pageLookup, skipMsgId: discussionRootMsgId, ct).ConfigureAwait(false);
            foreach (MessageBase mb in rep.Messages.Reverse())
            {
                if (mb is Message m)
                {
                    MessageItem mapped = MapMessage(m, pageLookup, fallbackChatId, repliesResolved: true);
                    if (discussionRootMsgId != 0 && mapped.ReplyToMsgId == discussionRootMsgId)
                    {
                        mapped.ReplyToMsgId = 0;
                        mapped.ReplySender = "";
                        mapped.ReplySnippet = "";
                    }
                    comments.Add(mapped);
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return CollapsePhotoAlbums(comments);
    }

    public async Task<(bool Ok, string Message, bool IsAlert)> ClickInlineCallbackAsync(long chatId, int messageId, byte[] data)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return (false, Loc.T("Нет активного подключения к Telegram.", "No active Telegram connection."), false);

        try
        {
            Messages_BotCallbackAnswer ans = await client.Messages_GetBotCallbackAnswer(peer, messageId, data: data)
                .ConfigureAwait(false);
            string msg = TextSanitizer.Clean(ans.message);
            if (string.IsNullOrWhiteSpace(msg) && !string.IsNullOrWhiteSpace(ans.url))
                msg = ans.url;
            return (true, msg, ans.flags.HasFlag(Messages_BotCallbackAnswer.Flags.alert));
        }
        catch (Exception ex)
        {
            return (false, ex.Message, false);
        }
    }

    public async Task<bool> SendReactionAsync(long chatId, int messageId, string? emoticon)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
        {
            LastError = Loc.T("Нет активного подключения к Telegram.", "No active Telegram connection.");
            return false;
        }

        try
        {
            Reaction[] payload = string.IsNullOrEmpty(emoticon)
                ? Array.Empty<Reaction>()
                : new Reaction[] { new ReactionEmoji { emoticon = emoticon } };
            await client.Messages_SendReaction(peer, messageId, payload).ConfigureAwait(false);
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<PollData?> VotePollAsync(long chatId, int messageId, string[] options)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
        {
            LastError = Loc.T("Нет активного подключения к Telegram.", "No active Telegram connection.");
            return null;
        }

        try
        {
            UpdatesBase updates = await client.Messages_SendVote(peer, messageId, options).ConfigureAwait(false);
            if (updates.UpdateList is not null)
            {
                foreach (Update u in updates.UpdateList)
                {
                    if (u is UpdateMessagePoll ump)
                    {
                        PollData? pd = MapPoll(ump.poll, ump.results);
                        if (pd is not null)
                            pd.PollId = ump.poll_id;
                        LastError = "";
                        return pd;
                    }
                }
            }
            LastError = "";
            return null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    static void DescribeDocumentIntoItem(Document doc, MessageItem item)
    {
        DocumentAttribute[] attrs = doc.attributes ?? Array.Empty<DocumentAttribute>();

        var sticker = attrs.OfType<DocumentAttributeSticker>().FirstOrDefault();
        if (sticker is not null)
        {
            item.MediaKind = MediaKind.Sticker;
            string alt = FormatReactionLabel(sticker.alt);
            item.MediaBadge = string.IsNullOrWhiteSpace(alt)
                ? Loc.T("Стикер", "Sticker")
                : $"{alt} {Loc.T("Стикер", "Sticker")}";
            return;
        }

        if (attrs.OfType<DocumentAttributeAnimated>().Any())
        {
            item.MediaKind = MediaKind.Gif;
            item.MediaBadge = "GIF";
            return;
        }

        var video = attrs.OfType<DocumentAttributeVideo>().FirstOrDefault();
        if (video is not null)
        {
            item.MediaDuration = video.duration;
            string dur = FormatDuration(video.duration);
            bool round = video.flags.HasFlag(DocumentAttributeVideo.Flags.round_message);
            item.MediaKind = round ? MediaKind.VideoNote : MediaKind.Video;
            item.MediaBadge = round ? Loc.T($"Кружочек {dur}", $"Video note {dur}") : Loc.T($"Видео {dur}", $"Video {dur}");
            return;
        }

        var audio = attrs.OfType<DocumentAttributeAudio>().FirstOrDefault();
        if (audio is not null)
        {
            item.MediaDuration = audio.duration;
            item.Waveform = audio.waveform;
            string dur = FormatDuration(audio.duration);
            if (audio.flags.HasFlag(DocumentAttributeAudio.Flags.voice))
            {
                item.MediaKind = MediaKind.Voice;
                item.MediaBadge = Loc.T($"Голосовое {dur}", $"Voice {dur}");
            }
            else
            {
                item.MediaKind = MediaKind.Audio;
                string label = TextSanitizer.Clean(audio.title);
                item.MediaBadge = string.IsNullOrWhiteSpace(label) ? Loc.T($"Аудио {dur}", $"Audio {dur}") : $"{label} ({dur})";
            }
            return;
        }

        var file = attrs.OfType<DocumentAttributeFilename>().FirstOrDefault();
        if (file is not null && !string.IsNullOrWhiteSpace(file.file_name))
        {
            item.DocumentFileName = TextSanitizer.Clean(file.file_name);
            item.MediaKind = MediaKind.File;
            item.MediaBadge = Loc.T($"Файл: {item.DocumentFileName}", $"File: {item.DocumentFileName}");
            return;
        }

        if (doc.mime_type is "image/webp" or "image/png" or "image/jpeg")
        {
            item.MediaKind = MediaKind.Sticker;
            item.MediaBadge = Loc.T("Изображение", "Image");
            return;
        }

        item.MediaKind = MediaKind.File;
        item.MediaBadge = Loc.T("Файл", "File");
    }

    static string BuildPreviewText(Message m)
    {
        if (!string.IsNullOrWhiteSpace(m.message))
            return TextSanitizer.CleanMessageText(m.message);

        return DescribeMediaShort(m.media);
    }

    static string DescribeMediaShort(MessageMedia? media) => media switch
    {
        MessageMediaPhoto => Loc.T("Фото", "Photo"),
        MessageMediaDocument { document: Document doc } => DescribeDocumentShort(doc),
        MessageMediaPoll poll => Loc.T($"Опрос: {poll.poll?.question?.text ?? ""}", $"Poll: {poll.poll?.question?.text ?? ""}").Trim(),
        MessageMediaGeo => Loc.T("Геопозиция", "Location"),
        MessageMediaVenue venue => Loc.T($"Место: {venue.title}", $"Venue: {venue.title}"),
        MessageMediaContact => Loc.T("Контакт", "Contact"),
        MessageMediaDice => Loc.T("Мини-игра", "Mini-game"),
        MessageMediaStory => Loc.T("История", "Story"),
        MessageMediaPaidMedia => Loc.T("Платное медиа", "Paid media"),
        not null and not MessageMediaWebPage => Loc.T("Медиа", "Media"),
        _ => "",
    };

    static string DescribeDocumentShort(Document doc)
    {
        DocumentAttribute[] attrs = doc.attributes ?? Array.Empty<DocumentAttribute>();
        if (attrs.OfType<DocumentAttributeSticker>().Any()) return Loc.T("Стикер", "Sticker");
        if (attrs.OfType<DocumentAttributeAnimated>().Any()) return "GIF";
        var v = attrs.OfType<DocumentAttributeVideo>().FirstOrDefault();
        if (v is not null) return v.flags.HasFlag(DocumentAttributeVideo.Flags.round_message) ? Loc.T("Кружочек", "Video note") : Loc.T("Видео", "Video");
        var a = attrs.OfType<DocumentAttributeAudio>().FirstOrDefault();
        if (a is not null) return a.flags.HasFlag(DocumentAttributeAudio.Flags.voice) ? Loc.T("Голосовое", "Voice") : Loc.T("Аудио", "Audio");
        var f = attrs.OfType<DocumentAttributeFilename>().FirstOrDefault();
        if (f is not null && !string.IsNullOrWhiteSpace(f.file_name)) return Loc.T($"Файл: {f.file_name}", $"File: {f.file_name}");
        return Loc.T("Файл", "File");
    }

    static bool IsSendBanned(ChatBannedRights? rights)
    {
        if (rights is null)
            return false;
        bool active = rights.until_date <= DateTime.UnixEpoch || rights.until_date > DateTime.UtcNow;
        if (!active)
            return false;
        return rights.flags.HasFlag(ChatBannedRights.Flags.send_messages)
            || rights.flags.HasFlag(ChatBannedRights.Flags.send_plain);
    }

    static bool ComputeIsNotMember(IPeerInfo? info) => info switch
    {
        Channel ch => ch.flags.HasFlag(Channel.Flags.left),
        Chat c => c.flags.HasFlag(Chat.Flags.left),
        _ => false,
    };

    public async Task<bool> JoinChatAsync(long chatId, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null)
            return false;

        try
        {
            ct.ThrowIfCancellationRequested();
            if (chatsById.TryGetValue(chatId, out ChatBase? cb) && cb is Channel ch)
            {
                Messages_ChatInviteJoinResult joinRes = await client.Channels_JoinChannel(new InputChannel(ch.id, ch.access_hash)).ConfigureAwait(false);
                if (joinRes is Messages_ChatInviteJoinResultOk ok && ok.updates?.Chats is not null)
                    IngestUsersAndChats(ok.updates.Users, ok.updates.Chats);
                ch.flags &= ~Channel.Flags.left;
                if (chatsById.TryGetValue(chatId, out ChatBase? refreshed) && refreshed is Channel rch)
                {
                    rch.flags &= ~Channel.Flags.left;
                    peerInfosById[chatId] = rch;
                    peersById[chatId] = rch.ToInputPeer();
                }
                LastError = "";
                return true;
            }
            LastError = Loc.T("Этот чат нельзя открыть по вступлению.", "Cannot join this chat.");
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> LeaveChatAsync(long chatId, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null)
            return false;

        try
        {
            ct.ThrowIfCancellationRequested();
            if (chatsById.TryGetValue(chatId, out ChatBase? cb))
            {
                if (cb is Channel ch)
                    await client.Channels_LeaveChannel(new InputChannel(ch.id, ch.access_hash)).ConfigureAwait(false);
                else if (cb is Chat legacy)
                    await client.Messages_DeleteChatUser(legacy.id, InputUser.Self).ConfigureAwait(false);
                LastError = "";
                return true;
            }
            LastError = Loc.T("Чат не найден.", "Chat not found.");
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    static bool ComputeCanSendMessages(IPeerInfo? info)
    {
        switch (info)
        {
            case User:
                return true;

            case Channel ch:
                if (ch.IsChannel)
                {
                    if (ch.flags.HasFlag(Channel.Flags.left))
                        return false;
                    return ch.flags.HasFlag(Channel.Flags.creator)
                        || (ch.admin_rights is not null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.post_messages));
                }

                if (ch.flags.HasFlag(Channel.Flags.creator))
                    return true;
                if (ch.admin_rights is not null && ch.admin_rights.flags != 0)
                    return true;
                if (ch.flags.HasFlag(Channel.Flags.left) && ch.flags.HasFlag(Channel.Flags.join_to_send))
                    return false;
                if (IsSendBanned(ch.banned_rights))
                    return false;
                if (IsSendBanned(ch.default_banned_rights))
                    return false;
                return true;

            case Chat c:
                if (c.flags.HasFlag(Chat.Flags.deactivated) || c.flags.HasFlag(Chat.Flags.left))
                    return false;
                if (c.flags.HasFlag(Chat.Flags.creator))
                    return true;
                if (c.admin_rights is not null && c.admin_rights.flags != 0)
                    return true;
                if (IsSendBanned(c.default_banned_rights))
                    return false;
                return true;

            default:
                return true;
        }
    }

    public bool CanSendMessages(long chatId)
    {
        if (peerInfosById.TryGetValue(chatId, out IPeerInfo? info))
            return ComputeCanSendMessages(info);
        if (chatsById.TryGetValue(chatId, out ChatBase? cb))
            return ComputeCanSendMessages(cb);
        return true;
    }

    public async Task<MessageItem?> SendMessageAsync(long chatId, string text, int replyToMsgId = 0, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
        {
            LastError = Loc.T("Нет активного подключения к Telegram.", "No active Telegram connection.");
            return null;
        }

        if (!CanSendMessages(chatId))
        {
            LastError = Loc.T("Нет прав отправлять сообщения в этом чате.", "You don't have permission to send messages here.");
            return null;
        }

        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            ct.ThrowIfCancellationRequested();
            Message sent = await client.SendMessageAsync(peer, text, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            LastError = "";
            DateTime localDate = sent.date.ToLocalTime();
            return new MessageItem
            {
                Id = sent.ID,
                SenderId = client.User?.id ?? 0,
                Sender = Loc.T("Вы", "You"),
                SenderInitials = Loc.T("В", "Y"),
                SenderAccentHex = AvatarColorFor(client.User?.id ?? 0),
                Text = TextSanitizer.CleanMessageText(sent.message),
                LocalDate = localDate,
                Time = localDate.ToString("HH:mm"),
                IsOutgoing = true,
                IsRead = chatId == AccountUserId,
                ReplyToMsgId = replyToMsgId,
            };
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    public async Task<(int Id, string Preview)> GetPinnedMessageAsync(long chatId, bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh
            && pinnedByChat.TryGetValue(chatId, out var cached)
            && (DateTime.UtcNow - cached.FetchedUtc).TotalSeconds < 180)
        {
            return (cached.Id, cached.Preview);
        }

        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return (0, "");

        try
        {
            ct.ThrowIfCancellationRequested();
            Messages_MessagesBase res = await client.Messages_Search(peer, null, new InputMessagesFilterPinned(), limit: 1)
                .ConfigureAwait(false);
            IngestMessagesResult(res);

            if (res.Messages is not null)
            {
                foreach (MessageBase mb in res.Messages)
                {
                    if (mb is Message m)
                    {
                        string preview = TextSanitizer.Clean(BuildPreviewText(m)).Replace('\n', ' ');
                        pinnedByChat[chatId] = (m.ID, preview, DateTime.UtcNow);
                        return (m.ID, preview);
                    }
                }
            }
            pinnedByChat[chatId] = (0, "", DateTime.UtcNow);
        }
        catch
        {
        }
        return (0, "");
    }

    public async Task<(int Members, int Online)> GetChatMemberCountAsync(long chatId, CancellationToken ct = default)
    {
        if (chatMemberCounts.TryGetValue(chatId, out var cached))
            return cached;

        if (State != LoginState.Connected || client is null)
            return (0, 0);

        if (!chatsById.TryGetValue(chatId, out ChatBase? cb))
            return (0, 0);

        try
        {
            ct.ThrowIfCancellationRequested();

            if (cb is Channel ch)
            {
                Messages_ChatFull full = await client.Channels_GetFullChannel(ch).ConfigureAwait(false);
                IngestUsersAndChats(full.users, full.chats);
                if (full.full_chat is ChannelFull cf && cf.participants_count > 0)
                {
                    var counts = (cf.participants_count, cf.online_count);
                    chatMemberCounts[chatId] = counts;
                    return counts;
                }
            }
            else if (cb is Chat c)
            {
                if (c.participants_count > 0)
                {
                    var counts = (c.participants_count, 0);
                    chatMemberCounts[chatId] = counts;
                    return counts;
                }

                Messages_ChatFull full = await client.Messages_GetFullChat(c.id).ConfigureAwait(false);
                IngestUsersAndChats(full.users, full.chats);
                if (full.full_chat is ChatFull cf && cf.participants is ChatParticipants cp && cp.participants is { Length: > 0 })
                {
                    var counts = (cp.participants.Length, 0);
                    chatMemberCounts[chatId] = counts;
                    return counts;
                }
            }
        }
        catch
        {
        }

        return (0, 0);
    }

    public async Task<PeerProfileInfo?> GetPeerProfileAsync(long peerId, bool currentMuted, CancellationToken ct = default)
    {
        if (State != LoginState.Connected || client is null || peerId == 0)
            return null;

        try
        {
            ct.ThrowIfCancellationRequested();

            if (usersById.TryGetValue(peerId, out User? u))
            {
                peersById[u.id] = u.ToInputPeer();
                peerInfosById[u.id] = u;

                string bio = "";
                try
                {
                    Users_UserFull full = await client.Users_GetFullUser(u).ConfigureAwait(false);
                    bio = TextSanitizer.Clean(full.full_user?.about);
                }
                catch
                {
                }

                string title = TextSanitizer.CleanName(FormatUserName(u), u.username, Loc.T($"Пользователь {u.id}", $"User {u.id}"));
                return new PeerProfileInfo
                {
                    PeerId = u.id,
                    Title = title,
                    Subtitle = BuildUserSubtitle(u),
                    Username = u.username ?? "",
                    Phone = u.phone ?? "",
                    Bio = bio,
                    Initials = TextSanitizer.BuildInitials(title),
                    AccentHex = AvatarColorFor(u.id),
                    HasPhoto = u.photo is UserProfilePhoto,
                    PhotoId = u.photo is UserProfilePhoto up ? up.photo_id : 0,
                    IsUser = true,
                    IsMuted = currentMuted,
                };
            }

            if (chatsById.TryGetValue(peerId, out ChatBase? cb))
            {
                peersById[cb.ID] = cb.ToInputPeer();
                peerInfosById[cb.ID] = cb;

                string title = TextSanitizer.CleanName(cb.Title, fallback: Loc.T($"Чат {cb.ID}", $"Chat {cb.ID}"));
                string bio = "";
                string subtitle = cb is Channel ch0 && ch0.IsChannel ? Loc.T("Канал", "Channel") : Loc.T("Группа", "Group");
                string username = "";

                if (cb is Channel ch)
                {
                    username = ch.username ?? "";
                    try
                    {
                        Messages_ChatFull full = await client.Channels_GetFullChannel(ch).ConfigureAwait(false);
                        IngestUsersAndChats(full.users, full.chats);
                        if (full.full_chat is ChannelFull cf)
                        {
                            bio = TextSanitizer.Clean(cf.about);
                            if (cf.participants_count > 0)
                            {
                                chatMemberCounts[cb.ID] = (cf.participants_count, cf.online_count);
                                subtitle = FormatMembersSubtitle(cf.participants_count, cf.online_count, ch.IsChannel);
                            }
                        }
                    }
                    catch
                    {
                    }
                }
                else if (cb is Chat c)
                {
                    if (c.participants_count > 0)
                    {
                        chatMemberCounts[cb.ID] = (c.participants_count, 0);
                        subtitle = FormatMembersSubtitle(c.participants_count, 0, isChannel: false);
                    }
                    try
                    {
                        Messages_ChatFull full = await client.Messages_GetFullChat(c.id).ConfigureAwait(false);
                        IngestUsersAndChats(full.users, full.chats);
                        if (full.full_chat is ChatFull cf)
                            bio = TextSanitizer.Clean(cf.about);
                    }
                    catch
                    {
                    }
                }

                return new PeerProfileInfo
                {
                    PeerId = cb.ID,
                    Title = title,
                    Subtitle = subtitle,
                    Username = username,
                    Bio = bio,
                    Initials = TextSanitizer.BuildInitials(title),
                    AccentHex = AvatarColorFor(cb.ID),
                    HasPhoto = cb.Photo is ChatPhoto,
                    PhotoId = cb.Photo is ChatPhoto cp ? cp.photo_id : 0,
                    IsUser = false,
                    IsMuted = currentMuted,
                };
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return null;
    }

    public ChatItem? CreateDirectChatItem(long userId)
    {
        if (!usersById.TryGetValue(userId, out User? u))
            return null;

        peersById[u.id] = u.ToInputPeer();
        peerInfosById[u.id] = u;
        string title = TextSanitizer.CleanName(FormatUserName(u), u.username, Loc.T($"Пользователь {u.id}", $"User {u.id}"));
        return new ChatItem
        {
            Id = u.id,
            Title = title,
            Subtitle = BuildUserSubtitle(u),
            Initials = TextSanitizer.BuildInitials(title),
            AccentHex = AvatarColorFor(u.id),
            IsUser = true,
            IsContact = u.flags.HasFlag(User.Flags.contact),
            IsBot = u.flags.HasFlag(User.Flags.bot),
            HasPhoto = u.photo is UserProfilePhoto,
            PhotoId = u.photo is UserProfilePhoto up ? up.photo_id : 0,
        };
    }

    public async Task<bool> ToggleChatPinnedAsync(long chatId, bool pinned)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return false;

        try
        {
            await client.Messages_ToggleDialogPin(new InputDialogPeer { peer = peer }, pinned).ConfigureAwait(false);
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> ToggleFolderChatPinnedAsync(int folderId, long chatId, bool pinned)
    {
        if (State != LoginState.Connected
            || client is null
            || !peersById.TryGetValue(chatId, out InputPeer? peer)
            || !dialogFiltersById.TryGetValue(folderId, out DialogFilterBase? fb))
        {
            return false;
        }

        long selfId = client.User?.id ?? 0;
        InputPeer[]? previous = null;
        try
        {
            InputPeer[] BuildUpdated(InputPeer[]? existing)
            {
                var list = new List<InputPeer>((existing?.Length ?? 0) + 1);
                if (pinned)
                    list.Add(peer);
                if (existing is not null)
                {
                    for (int i = 0; i < existing.Length; i++)
                    {
                        if (ExtractPeerId(existing[i], selfId) != chatId)
                            list.Add(existing[i]);
                    }
                }
                return list.ToArray();
            }

            switch (fb)
            {
                case DialogFilter f:
                    previous = f.pinned_peers;
                    f.pinned_peers = BuildUpdated(f.pinned_peers);
                    break;
                case DialogFilterChatlist cl:
                    previous = cl.pinned_peers;
                    cl.pinned_peers = BuildUpdated(cl.pinned_peers);
                    break;
                default:
                    return false;
            }

            await client.Messages_UpdateDialogFilter(folderId, fb).ConfigureAwait(false);
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            if (fb is DialogFilter f2)
                f2.pinned_peers = previous;
            else if (fb is DialogFilterChatlist cl2)
                cl2.pinned_peers = previous;
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> SetChatArchivedAsync(long chatId, bool archived)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return false;

        try
        {
            await client.Folders_EditPeerFolders(new[]
            {
                new InputFolderPeer { peer = peer, folder_id = archived ? 1 : 0 },
            }).ConfigureAwait(false);
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> MarkChatAllReadAsync(long chatId, int maxMessageId)
    {
        if (State != LoginState.Connected || client is null || maxMessageId <= 0)
            return false;

        try
        {
            if (chatsById.TryGetValue(chatId, out ChatBase? cb) && cb is Channel ch)
                await client.Channels_ReadHistory(ch, maxMessageId).ConfigureAwait(false);
            else if (peersById.TryGetValue(chatId, out InputPeer? peer))
                await client.Messages_ReadHistory(peer, maxMessageId).ConfigureAwait(false);
            else
                return false;
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> SetChatMutedAsync(long peerId, bool mute)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(peerId, out InputPeer? peer))
            return false;

        try
        {
            var settings = new InputPeerNotifySettings
            {
                flags = InputPeerNotifySettings.Flags.has_mute_until | InputPeerNotifySettings.Flags.has_silent,
                mute_until = mute ? new DateTime(2038, 1, 19, 0, 0, 0, DateTimeKind.Utc) : DateTime.MinValue,
                silent = mute,
            };
            await client.Account_UpdateNotifySettings(new InputNotifyPeer { peer = peer }, settings).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> ForwardMessagesAsync(long fromChatId, int[] messageIds, long toChatId)
    {
        if (State != LoginState.Connected || client is null || messageIds.Length == 0 || !peersById.TryGetValue(fromChatId, out InputPeer? fromPeer))
            return false;

        InputPeer? toPeer = toChatId == 0
            ? InputPeer.Self
            : peersById.TryGetValue(toChatId, out InputPeer? target) ? target : null;
        if (toPeer is null)
            return false;

        try
        {
            long[] randomIds = new long[messageIds.Length];
            for (int i = 0; i < randomIds.Length; i++)
                randomIds[i] = Helpers.RandomLong();
            await client.Messages_ForwardMessages(fromPeer, messageIds, randomIds, toPeer).ConfigureAwait(false);
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> DeleteMessagesAsync(long chatId, int[] messageIds)
    {
        if (State != LoginState.Connected || client is null || messageIds.Length == 0)
            return false;

        try
        {
            if (chatsById.TryGetValue(chatId, out ChatBase? cb) && cb is Channel ch)
                await client.Channels_DeleteMessages(new InputChannel(ch.id, ch.access_hash), messageIds).ConfigureAwait(false);
            else
                await client.Messages_DeleteMessages(messageIds, revoke: true).ConfigureAwait(false);

            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> ForwardMessageAsync(long fromChatId, int messageId, long toChatId)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(fromChatId, out InputPeer? fromPeer))
            return false;

        InputPeer? toPeer = toChatId == 0
            ? InputPeer.Self
            : peersById.TryGetValue(toChatId, out InputPeer? target) ? target : null;
        if (toPeer is null)
            return false;

        try
        {
            await client.Messages_ForwardMessages(
                fromPeer,
                new[] { messageId },
                new[] { Helpers.RandomLong() },
                toPeer).ConfigureAwait(false);
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> EditMessageAsync(long chatId, int messageId, string newText)
    {
        if (State != LoginState.Connected || client is null || !peersById.TryGetValue(chatId, out InputPeer? peer))
            return false;

        try
        {
            await client.Messages_EditMessage(peer, messageId, newText).ConfigureAwait(false);
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    public async Task<bool> DeleteMessageAsync(long chatId, int messageId)
    {
        if (State != LoginState.Connected || client is null)
            return false;

        try
        {
            if (chatsById.TryGetValue(chatId, out ChatBase? cb) && cb is Channel ch)
                await client.Channels_DeleteMessages(ch, new[] { messageId }).ConfigureAwait(false);
            else
                await client.Messages_DeleteMessages(new[] { messageId }, revoke: true).ConfigureAwait(false);

            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    string ResolveSenderName(Peer? peer)
    {
        if (peer is null)
            return "";

        if (usersById.TryGetValue(peer.ID, out User? u))
            return TextSanitizer.CleanName(FormatUserName(u), u.username);

        if (chatsById.TryGetValue(peer.ID, out ChatBase? cb))
            return TextSanitizer.CleanName(cb.Title, fallback: Loc.T("Чат", "Chat"));

        return "";
    }

    static string AvatarColorFor(long id) =>
        AvatarColors[(int)(Math.Abs(id) % AvatarColors.Length)];

    static string FormatUserName(User u) =>
        string.Join(" ", new[] { u.first_name, u.last_name }.Where(s => !string.IsNullOrWhiteSpace(s)));

    static string BuildUserSubtitle(User u)
    {
        string status = FormatUserStatus(u.status);
        if (!string.IsNullOrEmpty(status))
            return status;
        return u.username is { Length: > 0 } ? $"@{u.username}" : Loc.T("Личный чат", "Private chat");
    }

    static string FormatUserStatus(UserStatus? status) => status switch
    {
        UserStatusOnline => Loc.T("в сети", "online"),
        UserStatusOffline off => Loc.T($"был(а) {FormatTime(off.was_online.ToLocalTime())}", $"last seen {FormatTime(off.was_online.ToLocalTime())}"),
        UserStatusRecently => Loc.T("был(а) недавно", "last seen recently"),
        UserStatusLastWeek => Loc.T("был(а) на этой неделе", "last seen within a week"),
        UserStatusLastMonth => Loc.T("был(а) в этом месяце", "last seen within a month"),
        _ => "",
    };

    public static string FormatCompactCount(int count)
    {
        if (count <= 0)
            return "0";
        if (count < 1_000)
            return count.ToString(CultureInfo.InvariantCulture);
        if (count < 10_000)
            return $"{count / 1000} {count % 1000:000}";
        if (count < 1_000_000)
        {
            if (count < 100_000)
            {
                double k = Math.Round(count / 1000.0, 1, MidpointRounding.AwayFromZero);
                if (k >= 100.0)
                    return $"{(int)Math.Round(k)}K";
                return k.ToString("0.#", CultureInfo.InvariantCulture) + "K";
            }
            int kInt = (int)Math.Round(count / 1000.0, MidpointRounding.AwayFromZero);
            return kInt >= 1000 ? "1M" : $"{kInt}K";
        }
        if (count < 100_000_000)
        {
            double m = Math.Round(count / 1_000_000.0, 1, MidpointRounding.AwayFromZero);
            return m.ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }
        return $"{(int)Math.Round(count / 1_000_000.0, MidpointRounding.AwayFromZero)}M";
    }

    static string PluralizeRu(int count, string one, string few, string many)
    {
        int mod100 = Math.Abs(count) % 100;
        int mod10 = mod100 % 10;
        if (mod100 >= 11 && mod100 <= 14)
            return many;
        if (mod10 == 1)
            return one;
        if (mod10 >= 2 && mod10 <= 4)
            return few;
        return many;
    }

    public static string FormatMembersSubtitle(int members, int online, bool isChannel)
    {
        if (members <= 0)
            return isChannel ? Loc.T("Канал", "Channel") : Loc.T("Группа", "Group");

        string num = FormatCompactCount(members);
        if (Loc.IsEn)
        {
            string enNoun = isChannel
                ? (members == 1 ? "subscriber" : "subscribers")
                : (members == 1 ? "member" : "members");
            if (!isChannel && online > 0)
                return $"{num} {enNoun} · {FormatCompactCount(online)} online";
            return $"{num} {enNoun}";
        }

        string noun = members >= 10_000
            ? (isChannel ? "подписчиков" : "участников")
            : (isChannel
                ? PluralizeRu(members, "подписчик", "подписчика", "подписчиков")
                : PluralizeRu(members, "участник", "участника", "участников"));

        if (!isChannel && online > 0)
            return $"{num} {noun} · {FormatCompactCount(online)} в сети";

        return $"{num} {noun}";
    }

    static string FormatDuration(double seconds)
    {
        int total = Math.Max(0, (int)Math.Round(seconds));
        return $"{total / 60}:{total % 60:00}";
    }

    static string FormatTime(DateTime dt) =>
        dt.Date == DateTime.Today ? dt.ToString("HH:mm") : dt.ToString("dd.MM HH:mm");

    public void Dispose()
    {
        ResetClient();
        avatarSemaphore.Dispose();
        photoSemaphore.Dispose();
        docSemaphore.Dispose();
    }
}
