<div align="center">

<img src="assets/icon.png" width="128" alt="Better Notifications icon: a bell with a red dot">

# Better Notifications

See your messages while you play.

[![Download for Windows](assets/download-en.svg)](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe)

One small file, free and open source. For Windows 10 and 11.

[Türkçe](README.tr.md)

</div>

![Three notification cards over a game](assets/in-game-en.png)

## What is it?

Windows hides your notifications while you play a game. Better Notifications shows them on top of the game, in a small card that comes and goes by itself.

- **You stay in the game.** It keeps focus, and while you aim your clicks go straight through the card.
- **One click opens the chat.** When your cursor is visible, click the card to open that message.
- **Calls stand out.** The card turns slim and tall, and the edges of the screen keep pulsing until the call stops ringing.
- **Your viewers do not see it.** The card is left out of streams and recordings. You can change that.
- **You choose who gets through.** Every app, website, person and group can be switched on or off.
- **Quiet when you want it.** Set quiet hours, or right-click the bell and pause for an hour, for three, or until the morning. People on your *Important people* list still get through quiet hours.
- **It works with your apps.** WhatsApp, Discord, Telegram, browsers and anything else that sends Windows notifications.
- **It is light.** It uses about 30 MB of memory in the background and almost no processor time.
- **A small island at the top** shows what is playing and has Discord controls, if you want it. See *The island*.

## In games

![A call in Counter-Strike 2: a slim card at the bottom, with glowing screen edges](assets/game-call-en.jpg)

| A message in Counter-Strike 2 | A call in Battlefield 6 |
|---|---|
| ![Discord message card at the top](assets/game-message-en.jpg) | ![Call card in the top right corner](assets/game-corner-en.jpg) |

The card and the effect cannot be captured, so the app drew them onto these game screenshots. Player names are blurred, and the sender is made up.

## Download and start

1. **[Download BetterNotifications.exe](https://github.com/yusufrecepogluDev/better-notifications/releases/latest/download/BetterNotifications.exe).**
2. **Move it to a folder where it can stay**, such as Documents. There is no installer, this file is the whole app.
3. **Double-click it.** The app is not signed, so Windows may show a blue warning. Choose *More info*, then *Run anyway*.
4. **Allow notifications** if Windows asks. The app needs this to read them.
5. **Choose your apps** in the window that opens. Messaging apps are already on.
6. **On the *Card* page, press *Show a test card*** to see what it looks like. Then close the window and play.

The app keeps running next to the clock, under the bell icon. Click the bell to open the settings again. If you want it to start with your computer, turn on *General > Start with Windows*.

**Update:** right-click the bell, choose *Quit*, and replace the file with the new one. Your settings stay.

**Remove:** turn off *Start with Windows*, quit, and delete the file. Your settings are in `%APPDATA%\BetterNotifications`.

## Screenshots

| Choose your apps | Set up each app |
|---|---|
| ![List of apps with switches](assets/window-apps-en.png) | ![WhatsApp page: people, groups and calls](assets/window-whatsapp-en.png) |
| **Change the card** | **Pick a sound and an effect** |
| ![Card page in the dark look](assets/window-card-en.png) | ![Sound and effect page in the dark look](assets/window-sound-en.png) |

## The island

A small dark bar at the top centre of your main screen, like the camera cutout of a phone. It takes the keyboard only when you click into a text box on it, and gives it back when you are done. It hides while a game or video fills the screen (unless you choose *Show* or *Only while something plays* under *Over games and videos*), and clicks outside its small shape go to the window below. Pick how it looks under *Island* in the settings: *Notch only*, *Compact* (cover and small sound bars while something plays) or *With song title* (the title slides by when it is too long).

Click it to open it, or turn on *Open on hover* and just rest the mouse on it. It closes when the mouse leaves, or when you click somewhere else. It shows one page at a time, and a small switch at the top right changes between them.

| Media | Discord |
|---|---|
| ![Media page: cover, keys, seek bar and two volume sliders](assets/island-media-en.png) | ![Discord page: mute, deafen, soundboard, sharing and the voice channel](assets/island-discord-en.png) |
| **Voice channels** | **Hub** |
| ![Voice channel list with favourites](assets/island-channels-en.png) | ![Hub: open windows and browser tabs](assets/island-hub-en.png) |

- **Media:** the cover, title and artist, previous, play or pause and next, a thin line that shows where the song is (click or drag it to jump), and two volume sliders: one for the app that is playing (for a browser this is the whole browser) and one for the whole computer. Click a speaker to mute it. Click the cover to bring the app that is playing to the front. If the app cannot be told apart from others, its slider stays off, so nothing else gets turned down by mistake. When you have more than one sound output, a small button next to the keys lets you switch between headphones and speakers.
- **Discord:** mute, deafen, soundboard and sharing a window, all without opening Discord. The soundboard shows up to 8 favourites that you pick with the pencil. Sharing shows your open windows, and one click starts it; Discord only allows this for programs it recognises as games (its Registered Games setting can add others), and the island says so when it does not start. A sound from another server needs Nitro. Soundboard and sharing need a voice channel. You can also join a voice channel from the island: favourites and recent channels first, then your servers, and one click joins (a click while you are in another channel moves you). A small button next to the controls opens Discord itself.
- **Hub:** lists every open window and, below them, the tabs of your browsers (Chrome, Edge and Opera GX were tried). One click brings a window to the front or opens that tab. A minimised Edge or a fullscreen Opera does not show its tabs, so the browser itself is listed then.

Discord only lets an app control it for the person who made that app, so you make your own, once. It is free and takes about two minutes:

1. Open the [Discord developer portal](https://discord.com/developers/applications) and create a new application.
2. Copy its *Application ID* (under *General Information*) into *Island* in the settings.
3. Under *OAuth2*, add the redirect `http://127.0.0.1` and switch on *Public Client*. Save.
4. In the settings, press *Connect* and approve the request that appears in Discord.

No Discord client ID or secret is built into the app. After step 4 it connects by itself, also after Discord restarts. The sign-in is kept encrypted for your Windows account in `%APPDATA%\BetterNotifications\discord.dat`, never in the settings file. *Disconnect* deletes it.

## Good to know
- **Which games?** Borderless, windowed and most fullscreen games. Old *exclusive* fullscreen lets nothing on top, so there you only hear the sound.
- **No card appears?** The app itself has to send a Windows notification. Chats you muted in WhatsApp or Discord do not send one.
- **WhatsApp never sends any?** It cannot if User Account Control is turned off completely. Turn it back on and restart your computer.
- **Anti-cheat:** the app does not touch the game, it draws a normal window on top. No one can promise how a particular anti-cheat reacts.
- **Frame rate:** the glass card and the screen edge effect cost the graphics card a little while they are visible. The solid card costs next to nothing.

## Privacy

Your notifications are read on your computer and stay there. There is no account, no server and no tracking. The app goes online in two cases only. It downloads the sender's WhatsApp profile picture, from WhatsApp's own server. And if you set up Discord, it talks to discord.com to sign in when you press *Connect*, and again now and then to renew that sign-in. Nothing else leaves your computer: the media controls only talk to Windows, and the Discord controls only talk to the Discord app on your computer. The messages for Caps Lock and Num Lock are off by default; while they are on, Windows sends the app every key press, of which it looks only at Caps Lock, Num Lock and Shift, and nothing is stored or sent.

## For developers

The compiler is part of Windows, so there is nothing to set up. This builds `dist\BetterNotifications.exe` and runs the tests:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

The app speaks 15 languages, and each one is a single text file. To fix or add one, see [CONTRIBUTING.md](CONTRIBUTING.md).

[MIT license](LICENSE). Not affiliated with WhatsApp, Discord or any other app or game named here. The game screenshots belong to their owners and are not covered by the license.
