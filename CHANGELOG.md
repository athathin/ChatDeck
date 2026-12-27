# Changelog

What changed in each version of ChatDeck. The newest version is always on the
[releases page](https://github.com/athathin/ChatDeck/releases/latest), and ChatDeck installs it by itself (Settings › System).

## 0.2.7 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.
- `ChatDeck.exe --ask <question>` opens Quick ask with a question and answers it, for shortcuts and other programs.

Fixed:
- A settings or data file that another program holds open for a moment no longer makes ChatDeck start empty, and a damaged one is kept as a copy.
- Files that a drive has no Recycle Bin for are no longer deleted for good without asking.

## 0.2.5 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on ChatDeck's GitHub page is never
  installed; Settings › System then says so.

## 0.2.4 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put ChatDeck on the desktop and in the Start menu, or take it away again.

## 0.2.3 (22 Dec 2026)

Fixed:
- A command that starts a program no longer keeps the chat waiting until that program is closed.
- An update whose download stalls no longer keeps ChatDeck from opening: after 30 seconds without any data it gives up, ChatDeck starts
  as it is, and the update is tried again later.

## 0.2.2 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over ChatDeck's window and closes with it.

## 0.2.1 (19 Dec 2026)

Changed:
- The theme changes at once: picking Dark, Light or Follow Windows in Settings › Appearance repaints every open window, the
  title bars and the tray menu straight away, with no restart. Follow Windows also follows Windows while ChatDeck runs.

Bug fixes:
- In the light theme, code in answers was dark text on a near-black panel and couldn't be read. The code panel is light grey now.

## 0.2.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: sections on the left (General, Chat, Ollama, Talking and Code mode),
  then Appearance, System and Support, the same in every Deck app.
- Uninstall in Settings › System. With AppDeck installed it does it (and keeps its list right); without it, ChatDeck removes
  itself: its shortcuts and start-up entry go, and its folder (and, if you tick it, its data) go to the Recycle Bin.
- Settings › Support: Donate with PayPal, the GitHub page, and Report a problem.
- Chat's "Manage presets…" opens the Chat section.

## 0.1.3 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that ChatDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.
- No more build warnings from the tray menu code.

## 0.1.2 (13 Dec 2026)

Bug fixes:
- The tray menu's highlight has the same gap on both sides (it was lopsided).

## 0.1.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: ChatDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.
