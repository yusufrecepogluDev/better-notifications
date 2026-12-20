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
- **It works with your apps.** WhatsApp, Discord, Telegram, browsers and anything else that sends Windows notifications.
- **It is light.** It uses about 30 MB of memory in the background and almost no processor time.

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

## Good to know

- **Which games?** Borderless, windowed and most fullscreen games. Old *exclusive* fullscreen lets nothing on top, so there you only hear the sound.
- **No card appears?** The app itself has to send a Windows notification. Chats you muted in WhatsApp or Discord do not send one.
- **WhatsApp never sends any?** It cannot if User Account Control is turned off completely. Turn it back on and restart your computer.
- **Anti-cheat:** the app does not touch the game, it draws a normal window on top. No one can promise how a particular anti-cheat reacts.
- **Frame rate:** the glass card and the screen edge effect cost the graphics card a little while they are visible. The solid card costs next to nothing.

## Privacy

Your notifications are read on your computer and stay there. There is no account, no server and no tracking. The only thing the app downloads is the sender's WhatsApp profile picture, from WhatsApp's own server.

## For developers

The compiler is part of Windows, so there is nothing to set up. This builds `dist\BetterNotifications.exe` and runs the tests:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

The app speaks 15 languages, and each one is a single text file. To fix or add one, see [CONTRIBUTING.md](CONTRIBUTING.md).

[MIT license](LICENSE). Not affiliated with WhatsApp, Discord or any other app or game named here. The game screenshots belong to their owners and are not covered by the license.
