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
- **A dock at the bottom**, if you switch it on: your pinned apps and what is running, as a strip of icons that comes when the mouse rests at the bottom edge. It never takes the focus and stays away from games. The Windows taskbar stays as it is.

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

Click it to open it, or turn on *Open on hover* and just rest the mouse on it. It closes when the mouse leaves, or when you click somewhere else. It shows one page at a time, and the row of buttons at the top changes between them. Choose under *Island* in the settings which pages it has.

| Media | Discord |
|---|---|
| ![Media page: cover, keys, seek bar and two volume sliders](assets/island-media-en.png) | ![Discord page: mute, deafen, soundboard, sharing and the voice channel](assets/island-discord-en.png) |
| **Voice channels** | **Hub** |
| ![Voice channel list with favourites](assets/island-channels-en.png) | ![Hub: open windows and browser tabs](assets/island-hub-en.png) |
| **Controls** | **Clipboard** |
| ![Controls page: Wi-Fi, dark mode, sliders, keep awake and power keys](assets/island-quick-en.png) | ![Clipboard page: copied texts, a picture and files](assets/island-clipboard-en.png) |
| **Search** | **Tasks** |
| ![Search page: an app, a settings page, a folder and a file](assets/island-search-en.png) | ![Tasks page: processor and memory use per app](assets/island-tasks-en.png) |

- **Media:** the cover, title and artist, previous, play or pause and next, a thin line that shows where the song is (click or drag it to jump), and two volume sliders: one for the app that is playing (for a browser this is the whole browser) and one for the whole computer. Click a speaker to mute it. Click the cover to bring the app that is playing to the front. If the app cannot be told apart from others, its slider stays off, so nothing else gets turned down by mistake. When you have more than one sound output, a small button next to the keys lets you switch between headphones and speakers.
- **Discord:** mute, deafen, soundboard and sharing a window, all without opening Discord. The soundboard shows up to 8 favourites that you pick with the pencil. Sharing shows your open windows, and one click starts it; Discord only allows this for programs it recognises as games (its Registered Games setting can add others), and the island says so when it does not start. A sound from another server needs Nitro. Soundboard and sharing need a voice channel. You can also join a voice channel from the island: favourites and recent channels first, then your servers, and one click joins (a click while you are in another channel moves you). A small button next to the controls opens Discord itself.
- **Hub:** lists every open window and, below them, the tabs of your browsers (Chrome, Edge and Opera GX were tried). One click brings a window to the front or opens that tab. A minimised Edge or a fullscreen Opera does not show its tabs, so the browser itself is listed then.
- **Notifications:** the latest ones that came in, to read again or open with a click. Kept in memory only.
- **Controls:** Wi-Fi, Bluetooth, dark mode, microphone, muting the cards for an hour, brightness and volume, keeping the computer awake, lock, screenshot, Task Manager, sleep, restart and shut down. The last three ask for a second click. What the computer does not have is left out; night light, do not disturb and airplane mode open the settings of Windows.
- **Reminders:** timers, and reminders you type the way you would say them (*tea in 20 min*). They also ring while the island is off.
- **Notes and calendar:** a to-do list and short notes, and a month that shows your own reminders and to-dos. There is no online calendar. All of it stays on your computer.
- **Clipboard** (off until you switch it on): lists what you copy (texts, pictures, files); a click copies it again, the star keeps it at the top, and you can search. What password managers mark as secret is skipped, but a password copied from elsewhere would be listed. The list is in memory only, unless you choose to keep it; then it is saved encrypted for your Windows account. Switching the page off forgets everything.
- **Shelf:** drop files or folders onto the island to keep them at hand, and drag them out again. Only their places are remembered; nothing is copied, moved or deleted.
- **Tasks:** the load of the processor and the memory, and the six apps that weigh most, by processor or by memory (click either one). *End* asks once more and then asks the app's windows to close, so it can still ask about unsaved work; only if it is still there after five seconds can it be forced. Parts of Windows, programs that run as administrator and this app cannot be ended here. It looks every two seconds, and only while the page is open.
- **Usage** (screen time, off until you switch it on): how long each app was in front today and in the last 7 days. Not counted while the PC is locked or asleep, or after five minutes without input unless a game or video fills the screen. Stored for each day are only the app's name, its file name or app ID and a length of time, in one file encrypted for your Windows account (`%APPDATA%\BetterNotifications\screentime.dat`), for 30 days; the file also holds the day the app last ran. A button on the page deletes it all. It never leaves the PC.
- **Lyrics** (off until you switch it on): the words of the song that plays, the line being sung in the middle, from [LRCLIB](https://lrclib.net/) (no account). Click a line to jump there, if the player can; the wheel looks around. Words without times are scrolled by the wheel. Only music is asked about: known music players need a title and an artist; anything else, browsers too, also needs an album (or a YouTube music channel), so podcasts and videos that give an album count as music. Nothing is asked while the page is closed or the song is paused, and the words are kept in memory only.
- **Weather:** now, and five days including today, for a city you type in, from [Open-Meteo](https://open-meteo.com/) (no account, CC BY 4.0). Nothing is sent before you press Enter, there is no automatic location, and it is fetched only when you open the page, right after you choose a place, or when you press *Try again*.
- **Wallpaper** (off until you switch it on): the pictures of a folder on your PC (your Pictures folder until you choose another) as small previews; one click puts one on the desktop, on every screen or only on the one you choose. *Previous picture* brings back the one before, and *Fill*, *Fit* and *Span* say how it is placed. If you want, another one comes every hour or every day, by chance and without repeats, but never while a game or video fills the screen. Pictures are only read: nothing is downloaded, changed, moved or deleted, and pictures that are only in the cloud are left out. Choosing a picture here ends a slide show of Windows.
- **Looking into files on the shelf:** the eye next to a file shows it inside the island: pictures, the beginning of a text file, and for others (PDF, video, Office) the thumbnail Windows has for them, with size and date. The file is only read, never opened or started, and one that is only in the cloud is not downloaded.
- **Search:** type to find apps, Windows settings pages, and files and folders by name (from the Windows search index, so only where Windows indexes), or a sum such as `12*3,5` or `200+10%`. Arrows and Enter, or a click. Programs found among the files are never started, only shown in their folder. Nothing goes online, and what you type is neither logged nor kept.
- **Tools** (off until you switch it on): a unit converter, number bases, colours (hex, rgb, hsl), counting and changing the case of a text, and a password maker. Everything is worked out on your computer; a copied password is marked so that clipboard histories leave it out.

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

## Updates

Once a day the app looks for a new version on this project's GitHub page and tells you with one card and a line in the tray menu. Nothing is installed until you press *Install now*. Under *Settings > General > Updates* you can also let it install new versions by itself (only when no game is in front, the computer has not been touched for five minutes, no timer runs, no reminder is about to ring, nothing is paused or kept awake, and no unsaved clipboard list would be lost), or switch it off.

The download is used only if its size and SHA-256 are the ones GitHub gives for it and it really is this app in that version. The old version watches the new one for its first minute and is put back if it does not start or is ended in that minute. Installing restarts the app, which empties the list of recent notifications. The files are not signed: this protects against damaged and swapped downloads, not against someone who takes over the project's GitHub account. If the app's folder cannot be written to, you get a link to the release page instead; it never asks for administrator rights.

## Privacy

Your notifications are read on your computer and stay there. There is no account, no server of our own and no tracking. These are all the connections the app itself makes to the internet, always over HTTPS:

| Connects to | What for | What is sent | When | How to switch it off |
|---|---|---|---|---|
| WhatsApp's picture server (a `*.whatsapp.net` address taken from the notification) | The sender's profile picture | A request for that address, which WhatsApp put into the notification | A card is about to show a WhatsApp notification and the app has no current picture | *Settings > Card*: show only the app's name; or *Use the internet* |
| `discord.com/api/oauth2/token` | Signing in to Discord and renewing the sign-in, only if you set Discord up | Your application's ID, the sign-in code or renewal token, the matching check code, `http://127.0.0.1` as the redirect, the client secret if you entered one, and the app's name (`BetterNotifications`) | When you press *Connect*, and when the app connects to Discord and the sign-in has run out, is about to, or is no longer accepted | *Disconnect*, or *Use the internet* |
| `lrclib.net` | The words of the song for the lyrics page, which is off unless you switch it on | The artist, title, album and length of the playing song, and the app's name | Only while the lyrics page is open, once a song has played for about a second (from programs other than known music players only if it names an album, so podcasts and videos that do count as music); not again for a song it already has an answer for | Switch the page off, or *Use the internet* |
| `geocoding-api.open-meteo.com` | Finding the city for the weather page | The text you typed, the app's language and the app's name | Only when you press Enter in the city box | *Use the internet* |
| `api.open-meteo.com` | The weather | The chosen place's latitude and longitude rounded to two decimals, the units, and the app's name | Right after you choose a place; when you open the weather page and the last answer is more than half an hour old; when you press *Try again*. Never before you choose a place | Forget the place, switch the page off, or *Use the internet* |
| `api.github.com` | Looking for a new version of the app | The app's name, not even its version | Once a day while the app runs, first a few minutes after it starts, and when you press *Look now* | *Settings > General > Updates*: *Off*; or *Use the internet* |
| `github.com`, which sends the app on to a `*.githubusercontent.com` address | Downloading the new version | The app's name and the address of the file | When you press *Install now*, or by itself if you chose *Install them by themselves* | *Settings > General > Updates*; or *Use the internet* |

As with any connection, the server also sees your internet address. No cookies are sent. *Settings > General > Use the internet* is on by default; switched off, the app connects to nothing, and what is on the way is cancelled (except a Discord sign-in step already sent: its answer is waited for, at most 15 seconds, so that the sign-in is not lost). You then see initials instead of new WhatsApp pictures, there is no weather, there are no lyrics and no updates, and Discord cannot be signed in to or renewed (its controls keep working until the current sign-in runs out, about a week). Links you click, such as this project's page or the weather credit, open in your browser and are not affected.

Nothing else leaves your computer: the media controls only talk to Windows, and the Discord controls only talk to the Discord app on your computer. The messages for Caps Lock and Num Lock are off by default; while they are on, Windows sends the app every key press, of which it looks only at Caps Lock, Num Lock and Shift, and nothing is stored or sent.

## For developers

The compiler is part of Windows, so there is nothing to set up. This builds `dist\BetterNotifications.exe` and runs the tests:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Test
```

The app speaks 15 languages, and each one is a single text file. To fix or add one, see [CONTRIBUTING.md](CONTRIBUTING.md).

[MIT license](LICENSE). Not affiliated with WhatsApp, Discord or any other app or game named here. The game screenshots belong to their owners and are not covered by the license.
