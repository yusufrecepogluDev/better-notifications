<img src="assets/icon.png" width="96" alt="">

# Better Notifications

[Türkçe](README.tr.md)

**[Download BetterNotifications.exe](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe)** (one small file, no installer)

**Missing messages while you play?** Windows hides notifications during a game. Better Notifications shows them on top of it, without taking you out of the match.

![Three cards over a game scene](assets/card-en.png)

- The game keeps focus. Clicks go straight through the card while you aim.
- When you can see your cursor, clicking the card opens that chat.
- People watching your stream or recording do not see it.
- You choose which apps, people and groups get through.

![Settings window](assets/settings-en.png)

![Settings window, dark](assets/settings-dark-en.png)

## What you can set

| | |
|---|---|
| **Apps** | Every app on its own: WhatsApp, Discord, Telegram, browsers and anything else that sends Windows notifications |
| **WhatsApp** | People, groups and calls separately |
| **Discord** | Direct messages and server messages separately |
| **Browsers** | Every website separately. Messaging sites start on, all others start off |
| **People** | Show only some names, never show some names, or mark names as important |
| **Card** | Six positions, three sizes, how long it stays, and whether it shows the message, only the name or only the app |
| **Alert** | Screen edge effect, sound, volume, your own sound file (MP3, WAV, MP4 and more) |
| **Game** | Always, or only while something is fullscreen |

The settings follow the light or dark look of Windows, and everything in them can be reached with the keyboard.

## Install

You need Windows 11, or Windows 10 version 2004 or later, 64-bit.

1. Download [BetterNotifications.exe](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe), or build it yourself (below).
2. Put it in a folder where it can stay, not in Downloads, and run it. There is nothing to install.
3. If Windows asks, let it access your notifications.

The file is not signed, so Windows may show a blue warning the first time: choose *More info*, then *Run anyway*.

To update, quit the app from its tray icon and replace the file. To remove it, turn off *Settings > General > Start with Windows*, quit and delete the file. Your settings are in `%APPDATA%\BetterNotifications`.

## Languages

English, 简体中文, Español, العربية, Português, Bahasa Indonesia, Français, 日本語, Русский, Deutsch, हिन्दी, Türkçe, 한국어, Tiếng Việt, Italiano. The app starts in the language of Windows. Found a wrong word? Each language is one text file, see [CONTRIBUTING.md](CONTRIBUTING.md).

## Good to know

- **Borderless or windowed games work.** So do fullscreen games that use Windows' fullscreen optimizations, which is most of them. Old *exclusive* fullscreen does not let any window on top. There the built-in alert sounds play twice instead.
- **The app must send a Windows notification.** If you muted a chat in WhatsApp or turned off notifications in Discord, there is nothing to show.
- **Windows' own pop-ups are separate.** Outside a game, Windows may still show its pop-up, and viewers can see that one. *Settings > Game and stream* explains how to turn it off.
- **WhatsApp shows no notifications at all?** If User Account Control is turned off completely (`EnableLUA=0`), WhatsApp Desktop cannot send any. Turn it back on and restart.
- **Light on the system:** it sits in the tray with about 30 MB of memory and close to no processor time. The settings window is a separate process, so its memory is freed when you close it. The glass card and the edge effect have to read the screen, which costs the graphics card a little while they are visible. The solid card does not.
- **Anti-cheat:** the app does not touch the game. It draws a normal window on top, as many other overlays do. No one can promise how a particular anti-cheat reacts.

## Privacy

Notifications are read on your computer and stay there. There is no account, no server and no tracking. The only thing ever downloaded is the sender's WhatsApp profile picture, from WhatsApp's own server. The log file never contains names or messages.

To find pictures and to tell groups from people, the app reads Windows' notification database (`wpndatabase.db`). It never writes to it.

## Build

Nothing to install, the compiler is part of Windows:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

The result is `dist\BetterNotifications.exe`.

## Contributing

Adding a language takes one text file. See [CONTRIBUTING.md](CONTRIBUTING.md).

[MIT](LICENSE). Not affiliated with WhatsApp, Discord or any other app named here.
