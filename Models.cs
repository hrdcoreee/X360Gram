using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace X360Gram;

enum MediaKind
{
    None,
    Photo,
    Sticker,
    Voice,
    VideoNote,
    Video,
    Gif,
    Audio,
    File,
    Poll,
    Other,
}

sealed class TelegramConfig
{
    [JsonPropertyName("apiId")]
    public string ApiId { get; set; } = "";

    [JsonPropertyName("apiHash")]
    public string ApiHash { get; set; } = "";

    [JsonPropertyName("phone")]
    public string Phone { get; set; } = "";

    [JsonPropertyName("verificationCode")]
    public string VerificationCode { get; set; } = "";

    [JsonPropertyName("twoFactorPassword")]
    public string TwoFactorPassword { get; set; } = "";

    [JsonPropertyName("sessionPath")]
    public string SessionPath { get; set; } = "WTelegram.session";

    [JsonPropertyName("proxyUrl")]
    public string ProxyUrl { get; set; } = "";

    [JsonPropertyName("proxyEnabled")]
    public bool? ProxyEnabled { get; set; }

    [JsonPropertyName("proxyUser")]
    public string ProxyUser { get; set; } = "";

    [JsonPropertyName("proxyPass")]
    public string ProxyPass { get; set; } = "";

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "dark";

    [JsonPropertyName("fontScale")]
    public string FontScale { get; set; } = "normal";

    [JsonPropertyName("language")]
    public string Language { get; set; } = "auto";

    [JsonPropertyName("autoLoadPhotos")]
    public bool AutoLoadPhotos { get; set; } = true;

    [JsonPropertyName("notifications")]
    public bool NotificationsEnabled { get; set; } = true;

    [JsonPropertyName("notificationPosition")]
    public string NotificationPosition { get; set; } = "topRight";

    [JsonPropertyName("cacheLimitMb")]
    public int CacheLimitMb { get; set; } = 100;

    [JsonPropertyName("chatWallpaperPath")]
    public string ChatWallpaperPath { get; set; } = "";

    [JsonPropertyName("wallpaperDimPercent")]
    public int WallpaperDimPercent { get; set; } = 65;

    [JsonPropertyName("userId")]
    public long UserId { get; set; }
}

sealed class ChatItem
{
    public long Id { get; set; }

    [JsonIgnore]
    string? idKey;

    [JsonIgnore]
    public string IdKey => idKey ??= Id.ToString();

    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string LastMessage { get; set; } = "";
    public string Time { get; set; } = "";
    public int Unread { get; set; }
    public string Initials { get; set; } = "?";
    public string AccentHex { get; set; } = "#2B5278";

    public bool IsUser { get; set; }
    public bool IsContact { get; set; }
    public bool IsBot { get; set; }
    public bool IsGroup { get; set; }
    public bool IsChannel { get; set; }
    public bool IsMuted { get; set; }
    public bool IsPinned { get; set; }
    public bool IsArchived { get; set; }
    public bool HasUnread { get; set; }
    public bool HasPhoto { get; set; }
    public long PhotoId { get; set; }
    public int ReadOutboxMaxId { get; set; }
    public long LastMessageId { get; set; }
    public bool LastMessageIsOutgoing { get; set; }
    public int ParticipantsCount { get; set; }
    public int OnlineCount { get; set; }
    public bool CanSendMessages { get; set; } = true;
    public bool IsNotMember { get; set; }
    public bool IsForum { get; set; }
}

sealed class ForumTopicItem
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public int UnreadCount { get; set; }
    public bool IsPinned { get; set; }
    public bool IsClosed { get; set; }
    public string LastMessage { get; set; } = "";
    public string Time { get; set; } = "";
}

sealed class StickerPackInfo
{
    public long Id { get; set; }
    public long AccessHash { get; set; }
    public string Title { get; set; } = "";
    public int Count { get; set; }
    public bool IsRecent { get; set; }
}

sealed class PickerMediaItem
{
    public long DocumentId { get; set; }
    public string AltLabel { get; set; } = "";
    public bool IsGif { get; set; }
    public bool IsAnimatedSticker { get; set; }
}

sealed class ChatFolder
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public bool IsAllChats { get; set; }
    public bool IsArchive { get; set; }
    public HashSet<long> IncludedPeerIds { get; set; } = new();
    public HashSet<long> ExcludedPeerIds { get; set; } = new();
    public List<long> PinnedPeerIds { get; set; } = new();
    public bool IncludeContacts { get; set; }
    public bool IncludeNonContacts { get; set; }
    public bool IncludeGroups { get; set; }
    public bool IncludeBroadcasts { get; set; }
    public bool IncludeBots { get; set; }
    public bool ExcludeMuted { get; set; }
    public bool ExcludeRead { get; set; }
    public bool ExcludeArchived { get; set; }

    public bool Matches(ChatItem chat)
    {
        if (IsArchive)
            return chat.IsArchived;

        if (IsAllChats)
            return !chat.IsArchived;

        if (ExcludedPeerIds.Contains(chat.Id))
            return false;

        if (IncludedPeerIds.Contains(chat.Id) || PinnedPeerIds.Contains(chat.Id))
            return true;

        if (ExcludeArchived && chat.IsArchived)
            return false;

        if (ExcludeMuted && chat.IsMuted)
            return false;

        if (ExcludeRead && !chat.HasUnread)
            return false;

        return (IncludeContacts && chat.IsUser && chat.IsContact)
            || (IncludeNonContacts && chat.IsUser && !chat.IsContact && !chat.IsBot)
            || (IncludeBots && chat.IsBot)
            || (IncludeGroups && chat.IsGroup)
            || (IncludeBroadcasts && chat.IsChannel);
    }
}

sealed class MessageItem
{
    public long Id { get; set; }
    public long SenderId { get; set; }
    public string Sender { get; set; } = "";
    public string SenderInitials { get; set; } = "?";
    public string SenderAccentHex { get; set; } = "#2B5278";
    public bool SenderHasPhoto { get; set; }
    public long SenderPhotoId { get; set; }

    public string Text { get; set; } = "";
    public string Time { get; set; } = "";
    public DateTime LocalDate { get; set; }
    public bool IsOutgoing { get; set; }
    public bool IsRead { get; set; }

    public int ReplyToMsgId { get; set; }
    public string ReplySender { get; set; } = "";
    public string ReplySnippet { get; set; } = "";

    public MediaKind MediaKind { get; set; }
    public string MediaBadge { get; set; } = "";
    public bool HasPhotoMedia { get; set; }
    public long PhotoMediaId { get; set; }
    public int PhotoWidth { get; set; }
    public int PhotoHeight { get; set; }

    public long DocumentId { get; set; }
    public string DocumentMime { get; set; } = "";
    public string DocumentFileName { get; set; } = "";
    public long DocumentSize { get; set; }
    public double MediaDuration { get; set; }
    public byte[]? Waveform { get; set; }
    public bool HasDocumentThumb { get; set; }
    public long GroupedId { get; set; }
    public List<MessageItem>? AlbumItems { get; set; }
    public string ForwardedFrom { get; set; } = "";
    public bool IsEdited { get; set; }
    public int Views { get; set; }
    public PollData? Poll { get; set; }
    public List<List<InlineButtonItem>>? InlineButtons { get; set; }
    public int RepliesCount { get; set; }
    public bool HasComments { get; set; }
    public List<ReactionItem>? Reactions { get; set; }
    public List<TextEntitySpan>? Entities { get; set; }
}

enum TextEntityKind
{
    Bold,
    Italic,
    Code,
    Pre,
    Underline,
    Strike,
    Blockquote,
    Spoiler,
    Mention,
    Url,
    TextUrl,
}

sealed class TextEntitySpan
{
    public int Offset { get; set; }
    public int Length { get; set; }
    public TextEntityKind Kind { get; set; }
    public string Url { get; set; } = "";
}

sealed class ReactionItem
{
    public string Emoticon { get; set; } = "";
    public string Label { get; set; } = "*";
    public int Count { get; set; }
    public bool IsChosen { get; set; }
}

enum InlineButtonKind
{
    Callback,
    Url,
    Copy,
    SwitchInline,
    Other,
}

sealed class InlineButtonItem
{
    public string Text { get; set; } = "";
    public InlineButtonKind Kind { get; set; } = InlineButtonKind.Other;
    public byte[]? CallbackData { get; set; }
    public string UrlOrText { get; set; } = "";
}

sealed class PollOptionItem
{
    public string Option { get; set; } = "";
    public string Text { get; set; } = "";
    public int Voters { get; set; }
    public bool Chosen { get; set; }
    public bool Correct { get; set; }
}

sealed class PollData
{
    public long PollId { get; set; }
    public string Question { get; set; } = "";
    public bool IsClosed { get; set; }
    public bool IsQuiz { get; set; }
    public bool MultipleChoice { get; set; }
    public int TotalVoters { get; set; }
    public List<PollOptionItem> Options { get; set; } = new();
    public bool HasVoted => Options.Exists(o => o.Chosen);
}

sealed class PeerProfileInfo
{
    public long PeerId { get; set; }
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Username { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Bio { get; set; } = "";
    public string Initials { get; set; } = "?";
    public string AccentHex { get; set; } = "#2B5278";
    public bool HasPhoto { get; set; }
    public long PhotoId { get; set; }
    public bool IsUser { get; set; }
    public bool IsMuted { get; set; }
}

sealed class DialogsCacheSnapshot
{
    public string AccountName { get; set; } = "";
    public long AccountUserId { get; set; }
    public string AccountUsername { get; set; } = "";
    public string AccountPhone { get; set; } = "";
    public List<ChatItem> Chats { get; set; } = new();
    public List<ChatFolder> Folders { get; set; } = new();
}

sealed class ChatHistoryCacheSnapshot
{
    public long ChatId { get; set; }
    public int PinnedMessageId { get; set; }
    public string PinnedText { get; set; } = "";
    public long LastSyncedTopMsgId { get; set; }
    public List<MessageItem> Messages { get; set; } = new();
}
