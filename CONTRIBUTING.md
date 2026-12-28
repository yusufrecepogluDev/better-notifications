# Contributing

## Add a language

1. Copy `src/lang/en.ini` to `src/lang/xx.ini`, where `xx` is the two-letter language code (`de`, `es`, `fr`).
2. Translate the text after each `=`. Keep the part before it, and keep `{0}`.
3. Put the language's own name in the first line: `language=Deutsch`.
4. Run `build.ps1 -Test`. It reports missing or misspelled lines.

To try a translation without building, put the file in a folder called `lang` next to `BetterNotifications.exe` and restart the app. The new language appears under *Settings > General > Language*.

## Add an app or a website

Any app that sends Windows notifications already shows up. To have one treated as a messaging app (on by default, listed at the top), add the start of a part of its AppUserModelID to the lists in `src/AppCatalog.cs`. Messaging websites are in the same file.

Telling people, groups and calls apart needs a few lines in `src/Toast.cs` and a test in `tests/Tests.cs`.

## Code

The compiler that ships with Windows only knows C# 5, so `?.`, `$""` and similar are not available. In return, nobody has to install anything to build.

| File | Does |
|---|---|
| `NotificationWatcher.cs` | Polls Windows for new notifications |
| `ToastDb.cs` | Reads a notification's original XML |
| `Toast.cs` | Works out who, where and what kind, and applies the user's filters |
| `Avatars.cs` | Finds or downloads the sender's picture |
| `OverlayForm.cs` | Draws the card and the badge |
| `HazeEffect.cs` | Draws the screen edge effect |
| `TrayApp.cs` | Connects everything, tray icon |
| `Updates.cs`, `UpdateFiles.cs` | Look for a new version; put it in place, or take it back |
| `ui/` | Settings window |

Please never put names or message text in the log, and use made-up people in tests and pictures.
