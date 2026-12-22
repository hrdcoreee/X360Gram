# X360Gram

Standalone Telegram client for Xbox 360 built with .NET 10, [Xbox 360 ADK](https://digiex.github.io/Xbox360ADK/), and [WTelegramClient](https://github.com/wiz0u/WTelegramClient).

> [!WARNING]
> This app is in a very early stage of development. Expect bugs and occasional lag/stuttering.

## Build

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet build -c Release
```

The Xbox 360 build (`default.xex` and required files) will be placed in `bin/Release/xbox/`.

## Setup

Copy the builded contents of `bin/Release/xbox/` to your Xbox 360 and launch `default.xex`.
On first launch, enter your Telegram `api_id` and `api_hash` (from https://my.telegram.org) and sign in via QR code or phone number, or pre-fill `telegram.json`.
