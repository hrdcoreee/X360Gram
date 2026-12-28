# X360Gram

Standalone native Telegram client for **Xbox 360** built with **.NET 10**, [Xbox 360 ADK](https://digiex.github.io/Xbox360ADK/), and [WTelegramClient](https://github.com/wiz0u/WTelegramClient).

> [!WARNING]
> X360Gram is a community homebrew project in active development. Occasional bugs or stutters on Xbox 360 hardware may still occur.

<!-- Add 1–2 screenshots here once uploaded to the repo (e.g. docs/screenshots/main.png) -->
<!-- ![X360Gram on Xbox 360](docs/screenshots/main.png) -->

## Features

- **Full Telegram Client** — chats, folders, archive, pinned chats, global search, groups, channels with comments, and forum supergroup topics.
- **Messaging & Expressions** — replies (with jump-to-original & return stack), forwarding, editing, deleting, multi-select batch actions, reactions, polls, rich text formatting, spoilers, full-color Twemoji, and an Emoji / Sticker / GIF picker.
- **Media & Files** — photos (zoom, pan, rotate), videos, voice messages, video notes, stickers, albums, Shared Media browser, and a built-in Xbox 360 File Explorer to attach or save files to HDD/USB.
- **Console-First UI** — gamepad navigation with native Xbox 360 button glyphs, smooth right-stick scrolling, Dark / AMOLED / Xbox Blades themes, custom chat wallpapers, and English / Russian localization.
- **Networking & Self-Updates** — QR code or phone + 2FA sign-in, built-in SOCKS5 proxy with live hot-switching, and in-app GitHub self-updater with automatic restart.

## Installation & Setup

1. Download the latest release `.zip` from the [Releases](https://github.com/hrdcoreee/X360Gram/releases) page.
2. Extract its contents to your Xbox 360 (HDD or USB) and launch `default.xex`.
3. Get your `api_id` and `api_hash` from [my.telegram.org](https://my.telegram.org).
4. Enter them directly on the console and sign in via **QR code** or **phone number**, or pre-fill `telegram.json` next to `default.xex`:

```json
{
  "apiId": "12345678",
  "apiHash": "your_api_hash",
  "phone": "",
  "sessionPath": "WTelegram.session",
  "proxyUrl": "",
  "proxyUser": "",
  "proxyPass": ""
}
```

> [!TIP]
> If Telegram is blocked on your network, press **Y** on the sign-in screen (or go to **Settings → Proxy (SOCKS5)**) to configure and toggle a SOCKS5 proxy without restarting.

## Controls

| Button | Chat List | Inside Chat |
| :--- | :--- | :--- |
| **D-Pad / Left Stick** | Navigate chats | Select messages |
| **Right Stick** | — | Smooth scroll / Open profile (click) |
| **A** | Open chat | Open media / Play voice / Reply |
| **B** | Clear search | Back to chat list |
| **X** | Settings | Settings |
| **Y** | Chat actions | Message actions (reply, forward, save, multi-select, etc.) |
| **LB / RB** | Switch folders | Switch folders / Tabs in overlays |
| **START** | Write message | Write message / Open channel comments |
| **BACK** | Search chats | Search / Stickers & GIFs |
| **BACK + START** | Exit app | Exit app |

## Building from Source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet build -c Release
```

The ready-to-copy Xbox 360 build (`default.xex` and required files) is output to `bin/Release/xbox/`.

## Credits

- [Xbox 360 ADK](https://digiex.github.io/Xbox360ADK/) — .NET 10 / Avalonia runtime & tooling for Xbox 360
- [WTelegramClient](https://github.com/wiz0u/WTelegramClient) — Telegram MTProto client library
- [Twemoji Mozilla](https://github.com/mozilla/twemoji-colr) — color emoji font
