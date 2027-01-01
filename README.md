<p align="center">
  <img src="./assets/readme-banner.svg" width="640" alt="Twyx — Dual-pane terminal file manager" />
</p>

Twyx is a dual-pane terminal file manager for Windows inspired by Total Commander and Yazi.

File operations run in the background while keeping both panes responsive. Progress and status messages appear on the bottom pane border, above a single configurable key hints bar.

## Install on Windows

Open [Releases](https://github.com/paelyx/twyx/releases) and choose a version. Pre-releases are for testing.
Check **Settings → System → About → System type**. Use **x64** for Intel or AMD and **ARM64** for Windows on Arm.
Both packages include the .NET runtime. You can run Twyx from PowerShell in Windows Terminal or WezTerm.

| Download | Settings |
| --- | --- |
| `twyx-win-x64.exe` or `twyx-win-arm64.exe` | User profile by default |
| `twyx-win-x64-portable.zip` or `twyx-win-arm64-portable.zip` | Beside the executable in a writable folder |

Download `SHA256SUMS.txt` from the same release. In PowerShell, set the exact downloaded filename and verify it before use.

```powershell
$file = 'twyx-win-x64.exe'
$digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
if ((Get-Content -LiteralPath SHA256SUMS.txt) -cnotcontains "$digest  $file") {
    throw 'Checksum mismatch. Do not run this download.'
}
```

For a standalone installation, rename the verified file to `twyx.exe` and place it in a dedicated folder.
For portable mode, extract the ZIP into its own writable folder. Keep the empty `portable` file beside `twyx.exe`.
On first launch Twyx creates `settings.json`. Edit that file and restart. Use `settings.example.json` as a reference.
To upgrade, close Twyx and extract the new verified ZIP over the old folder. Your `settings.json` stays in place.

Run `.\twyx.exe --version` in the installation folder, then `.\twyx.exe`. To launch from anywhere, add the folder
to **Environment Variables → User variables → Path → New**, open a new PowerShell session and run `twyx --version`.
Check `Get-Command twyx` if you have multiple copies. Press `F1` for help and `Ctrl+Q` to exit with default settings.

## Keybindings and settings

To configure Twyx with an AI agent, share the [configuration guide](packaging/portable/AGENTS.md)
for your version and specify the executable you use. In a portable installation, open the folder containing
`twyx.exe` in your agent and try this request.

> Read AGENTS.md and configure Twyx in this folder. Add Insert as a second way to mark an item and move down.
> Make folder names light blue (#80C8FF). Keep my other settings and tell me how to verify the changes.

Every Twyx shortcut is configurable under `keybindings` in `settings.json`, with all shipped defaults defined in [settings.json](src/Paelyx.Twyx.Host/settings.json). Default shortcuts (bound to physical keys across keyboard layouts):

| Shortcut | Action |
| --- | --- |
| `F1` | Open scrollable keyboard shortcuts help (works even when `ui.showKeyHints` is `false`) |
| `Tab` | Switch active pane |
| `Alt+1` / `Alt+2` | Open drive selector above the left / right pane (`←`/`→` or `1`–`9` highlight, `Enter` or drive letter opens root, `Esc` cancels) |
| `Enter` / `Backspace` | Open file with its default Windows application or open directory (or parent when `[..]` is selected) / go to parent directory |
| `Ctrl+Right` / `Ctrl+Left` | Open the focused folder or reveal the focused file (without launching it) in the right pane (from left) or left pane (from right), keeping focus, tabs, and marks in the source pane |
| `Alt+[` / `Alt+]` | Go back / forward in the active tab's session folder history (`historyBack` / `historyForward`; restores cursor and scroll; an unavailable entry shows an error, stays in the current folder, and removes that entry so pressing again skips past it — see [portable configuration guide](packaging/portable/AGENTS.md#pane-and-active-filter) for remapping) |
| `Right` / `Left` | Expand / collapse directory branch inline |
| `Shift+Left` | Collapse all expanded directory branches in the active pane, selecting the containing top-level folder and keeping hidden marks (clears active filter if branches are collapsed) |
| `Ctrl+Up` / `Ctrl+Down` | Jump between expanded branches |
| `Ctrl+L` | Go to a directory or locate a file in the active pane |
| `Ctrl+D` | Open favorite folders list (`Enter` opens folder, `F2` renames inline, `Del` removes bookmark, `F3` previews full path, `Esc` closes) |
| `Ctrl+Shift+D` | Add folder under cursor (or parent of focused file, or current directory on `[..]` / empty dir) to favorites |
| `Ctrl+R` | Refresh active pane (and retry after refresh error) |
| `Alt+N` | Sort active pane by Name (`Name ↑` A–Z, then `Name ↓` Z–A; folders stay first) |
| `Alt+T` | Sort active pane by Type (`Type ↑` A–Z, then `Type ↓` Z–A; folders at end A–Z) |
| `Alt+D` | Sort active pane by Date (`Date ↓` newest first, then `Date ↑` oldest first; folders with files) |
| `Alt+S` | Sort active pane by Size (`Size ↓` largest first, then `Size ↑` smallest first; folders at end A–Z) |
| `Space` | Toggle mark on the focused entry without moving the cursor |
| `Shift+Down` | Toggle mark on the focused entry and move to the next eligible row |
| `Shift+Up` | Toggle mark on the focused entry and move to the previous eligible row |
| `Ctrl+A` | Mark all eligible entries in the active pane's current view (including off-screen rows), preserving existing marks |
| `Ctrl+Shift+A` | Clear all marks in the active pane, including hidden marks |
| `Alt+P` | Pin the active pane's current folder as a tab (first pin turns the current view into a tab; subsequent pins append a new tab) |
| `Ctrl+Alt+Left` / `Ctrl+Alt+Right` | Switch to the previous / next tab in the active pane (wraps around) |
| `Alt+Home` | Return the selected tab in the active pane to its pinned home folder |
| `Alt+W` | Close the selected tab in the active pane (closing the last tab hides the tab bar and stays in the current folder) |
| `Type characters` | Filter the active pane by entry name prefix (including expanded branches; no disk reads) |
| `Backspace` / `Esc` *(in filter)* | Delete last filter character (grapheme) / clear active filter and restore previous selection |
| `F2` | Rename selected file or folder (selects file stem before extension; cursor-only) |
| `F5` | Copy marked items (or selected item when no marks exist) to the other pane's directory |
| `F6` | Move marked items (or selected item when no marks exist; same-volume atomic move or verified cross-volume move) |
| `F7` | Create a new empty folder in the active directory or selected item's parent |
| `Ctrl+N` | Create a new empty file in the active directory or selected item's parent |
| `Ctrl+C` / `Ctrl+X` | Copy or cut marked files and folders (or the focused item) to the Windows clipboard |
| `Ctrl+V` | Review and paste files into the current folder of the active tab |
| `Alt+Shift+C` | Copy the full path of the focused item to the Windows clipboard (ignores marks) |
| `Ctrl+Shift+C` | Copy the name (with extension) of the focused item to the Windows clipboard (ignores marks) |
| `Del` | Move marked items (or selected item) to Windows Recycle Bin (with confirmation) |
| `Shift+Del` | Permanently delete marked items (or selected item; with explicit confirmation) |
| `Esc` | Close dialog, clear active filter, cancel drive selection, or request cancellation of the active background operation |
| `Ctrl+Q` | Exit Twyx (prompts to stay or cancel if an operation is running) |

A horizontal drive bar sits above each pane, highlighting the active pane's current drive in yellow and the other pane's current drive in muted gold. In WezTerm both highlights have rounded ends. Plain mode shows square brackets such as `[C:]`. Press `Alt+1` or `Alt+2` to focus the left or right drive bar. The file cursor disappears until you leave the selector. The selected drive shows `C:` with rounded ends in WezTerm or `‹C:›` in plain mode. Use `←` / `→` or the unmodified digits `1`–`9` (built-in positional input, counted left to right from the start of the full drive list regardless of drive letters) to move the highlight without opening a folder or leaving the selector—for example, with `C: D: F:`, pressing `1` highlights `C:`, `2` highlights `D:`, and `3` highlights `F:`. Configured drive-selector shortcuts take priority (for example `Alt+1`/`Alt+2` switch sides, and a custom binding on a digit runs that command); unbound `0`, out-of-range numbers, and modified digits leave the selection unchanged. Each digit immediately replaces the previous selection, and `←` / `→` continue from the new position. Press `Enter` to open the highlighted drive root, or press a drive letter directly to open it immediately without confirmation—even when reselecting the current drive (for example `C:\Work` → `C:\`). Press `Esc` to cancel without changing directory or canceling an in-flight file operation. Inside subdirectories, a pinned `[..]` row appears at the top of the list for navigating to the parent directory (hidden at drive and UNC share roots).

### Quick type-to-filter

Start typing any printable character not bound to a command in the active pane to filter it immediately by entry name prefix (`StringComparison.OrdinalIgnoreCase`, including extensions; spaces and punctuation are literal). Filtering searches only the open directory and currently expanded branches in memory—it never reads disk, inspects metadata, or auto-expands collapsed folders.

- **Context and eligibility:** Matching descendants keep their minimal chain of expanded ancestor folders visible in a dimmed style for context. Context ancestors, `[..]`, and status rows cannot be selected, marked, or targeted. Direct matches retain their indentation, per-branch sorting, and full paths (so identically named files in different branches stay distinct).
- **Independent per pane:** Each pane keeps its own filter query, match counter (`Filter: rep · 3`, or `No matches` inside the pane even when `ui.showKeyHints` is `false`), and saved origin position. `Tab` switches between panes without disturbing either filter. Long queries clip from the start so the latest typed characters stay visible.
- **Navigation and opening:** Arrow keys, `Home`, `End`, `PageUp`, and `PageDown` move across direct matches while keeping ancestor context visible when space allows. `Enter` on a matching folder opens it and clears the filter on success (preserving the query and selected match if opening fails). `Enter` on a matching file opens it with its default Windows application without clearing the filter or changing either pane. `Right` (`keybindings.expand`) on a matching folder clears the filter in one step, keeps the cursor on that folder in the full tree, scrolls it into view, and expands it in the background (or reveals its already-expanded contents without stepping inside; a second `Right` enters the first child). On loading or already-known empty folders it clears the filter without re-reading; load errors appear next to the folder in the full tree. On files, context ancestors, or zero matches, `Right` keeps the filter active without reading disk. Successful drive selection and Go to path also clear the filter; refreshing the same directory keeps it active. Collapse (`Left`) is paused while filtering; `Shift+Left` (`keybindings.collapseAll`) clears the active filter when expanded branches exist, collapses all branches, and focuses the top-level branch (or saved filter origin at zero matches; when no branches are expanded, both the filter and selection stay unchanged). `Ctrl+Up` / `Ctrl+Down` jump only between expanded branches that are direct matches.
- **Editing and clearing:** Inside a filter, `Space` inserts a literal space instead of toggling a mark, `Backspace` (`keybindings.filterBackspace`) removes one grapheme cluster, and `Esc` (`keybindings.filterClear`) clears the filter. Removing the last character or pressing `Esc` restores the previously focused row and scroll position in one step without navigating up (falling back to the nearest surviving item if it was deleted). When a background file operation is running, `Esc` clears the active filter first and shows `Esc Clear filter`; a second `Esc` requests operation cancellation.
- **Marks and batch operations:** `Shift+Down` and `Shift+Up` toggle and move across direct matches. `Ctrl+A` marks all direct matches in the filtered view (including off-screen ones) while preserving hidden marks—including marks placed on context ancestors before filtering. `Ctrl+Shift+A` clears all marks. At zero matches, cursor-based actions are disabled, while marked batch operations keep working with hidden-mark warnings.
- **Configuration:** Set `"ui": { "typeToFilter": false }` in `settings.json` to disable starting a filter by typing. Customize or disable `filterBackspace` and `filterClear` under `keybindings` (no hardcoded fallbacks exist in code). Older and portable `settings.json` files inherit `ui.typeToFilter: true`, `filterBackspace: "Backspace"`, and `filterClear: "Esc"` automatically.

### Marking and batch operations

Each pane maintains an independent set of marked files and folders identified by full path (not row index or basename). Marked rows show a `*` indicator in the left margin regardless of cursor highlight or colors, and the pane header shows the total and hidden counts (for example `5 marked · 2 hidden`, or `M5 H2` in narrow panes).

- **Eligible items:** Only real files and directories can be marked; `[..]`, placeholders, error rows, and filter-context ancestors are excluded. `Shift+Down` and `Shift+Up` toggle the mark on the row under the cursor before moving to the next or previous eligible row (staying on the current row at either edge). `Ctrl+A` marks all eligible rows in the current view without scanning collapsed folders on disk and preserves any earlier hidden marks.
- **Persistence and clearing:** Marks stay intact across cursor movement, pane switching, scrolling, sorting, branch collapse, failed navigation, and reopening the same root. Confirmed removals or type changes are reconciled on refresh and branch re-expansion. Navigating successfully to a different root directory clears that pane's marks. Moving a marked item outside the pane's root also removes its mark. When a collapsed branch reopens, only exact names retain their marks.
- **Targeting rules:** When the active pane has at least one mark, `F5` (Copy), `F6` (Move), `Del` (Recycle), and `Shift+Del` (Delete permanently) target **only** the marked items of the active pane—the unfocused cursor item is never implicitly added, and operations work even when the cursor is on `[..]`. With no marks, all four commands keep single-item behavior (including renaming the destination in Copy/Move). `F2` (Rename), `Enter`, `F7`, `Ctrl+N`, `Alt+Shift+C` (Copy full path), and `Ctrl+Shift+C` (Copy name) always remain cursor-based. On a file, `Enter` passes only that single absolute path to Windows ShellExecute (the default action, as with double-clicking in Explorer) in the background without affecting either pane's directory, expanded branches, cursor, scroll position, or marks. An already-running application may accept the document without spawning a new process; if launching fails, Twyx displays an error dialog naming the original file once any open dialog closes. Because Windows runs the file's default action, pressing `Enter` on an executable file or script can launch it directly.
- **Copying paths and names:** `Alt+Shift+C` (`keybindings.copyFullPath`) and `Ctrl+Shift+C` (`keybindings.copyName`) write one plain-text line to the Windows clipboard for the focused entry—preserving case, spaces, Unicode, and UNC prefixes, with no quotes, escaping, trailing directory separator, or newline. Inside expanded branches and filters they copy the actual entry under the cursor (never truncated display text). On `[..]`, status rows, context ancestors, empty lists, loading directories, or errors they leave the clipboard unchanged without showing a success message. Writes run off the UI thread in order without blocking navigation or active file operations, and report `Path copied`, `Name copied`, `Clipboard is busy. Try again.`, or `Clipboard is unavailable.` transiently on the bottom border (even when `ui.showKeyHints` is `false`). **Terminal shortcut note:** in default WezTerm settings, `Ctrl+Shift+C` is bound to `CopyTo(Clipboard)` and may be intercepted by the emulator before reaching Twyx. Twyx keeps both the requested binding and normal terminal text copying unchanged. When the terminal captures the key, press `F1` (`showKeybindings`) from a pane or filter and explicitly choose `Copy path` or `Copy name` (normal closing and `Enter` in the list copy nothing), or remap `copyName` in `settings.json`. Setting either action to `null` disables both its shortcut and its button in `F1` help.
- **Deduplication and recursive scope:** If both a directory and its descendant are marked, Twyx collapses them into one effective target for the outer directory (using path components, so `src` never matches `src-old`) and lists covered descendants in the review dialog. Marked directories are always processed recursively with all contents, including hidden or filtered descendants.
- **Hidden marks and confirmation:** Marks that are currently outside the visible rows (for example inside a collapsed branch) are counted as hidden (the Windows `Hidden` file attribute does not affect this count). Before execution, a single scrollable review dialog lists sources and resolved destinations for Copy/Move. Use Prev and Next above the list to browse up to 64 items per page, including covered marks or conflicts. If the review does not fit, enlarge the terminal before confirming. In narrow windows, the permanent deletion button may read `Erase (64 hidden)`. If the count does not fit on the button, the warning above the list still shows the full hidden count. Press `F3` to inspect the full text of the selected line. If `showFullPath` is disabled, long lines wrap. With no hidden marks, press `Enter` in the destination field to confirm Copy or Move. If validation is still running, Twyx waits for it to succeed. Editing the destination or leaving the field cancels the pending confirmation. With hidden marks, activate the action button explicitly. Pressing `Enter` in the review list never starts an operation. Deletion dialogs always focus `Cancel` by default and keep Recycle Bin strictly separate from permanent deletion with no fallback.
- **Conflict checking, cancellation, and retries:** For batch Copy/Move, each effective target is placed under its own basename inside the chosen existing destination directory. Duplicate destinations within the batch, existing targets, missing or replaced sources, unsupported junctions/reparse points, self-targets, and destinations inside any marked folder are validated before writing and revalidated again before the first write at execution time; any conflict blocks the batch without merging or overwriting. A batch runs as one cancellable background job showing item progress (for example `2/5 · Copy · report.csv`). On cancellation or the first error/partial completion, Twyx stops scheduling remaining items, reports succeeded, failed, partial, cancelled, and not-started paths without claiming rollback, clears marks for succeeded items (and covered descendants), and keeps remaining valid sources marked so you can review or retry. When a check confirms that a source disappeared or was replaced, Twyx clears its original mark and any marks covered by it in both panes. This includes changes detected during transfer preview or after a permanent deletion has already removed some files. Review and explicitly mark a replacement before retrying. An access error alone keeps the marks intact.
- **Results and retries:** A fully successful batch shows the number of completed targets in the status bar. Cancelling with targets still waiting opens the detailed report even if the first target never finished. Use Prev and Next to browse up to 64 targets or remaining originals per page. Each page shows why the batch stopped. For failures inside a folder, the report includes the affected path and the phase when available. Both panes drop hidden marks for confirmed removals, including individual files removed before cancellation. If a check detects a missing or replaced item inside a folder, Twyx clears the old marks on that item and its descendants. The unchanged parent stays marked. If you refresh and mark a replacement while a job is running, the earlier job leaves that new mark on the replacement.

### Copy, cut and paste files

Use `Ctrl+C` (`copyFiles`) or `Ctrl+X` (`cutFiles`) in a pane or filter. Twyx uses the same sources as F5/F6,
including hidden marks in the active tab. A marked folder covers its entire tree. Review hidden marks before
sharing the list with Windows. Copying or cutting leaves marks and originals in place. Without marks, selecting
`[..]` or an empty row leaves the clipboard unchanged. If another application changes the clipboard while
Twyx prepares the list or before a queued paste reads it, Twyx keeps the newer contents and cancels
the queued paste. Press `Ctrl+V` again to review the current clipboard.

Press `Ctrl+V` (`pasteFiles`) to paste a Windows file list from Twyx or Explorer. The destination is the open
folder of the active tab, even on a subfolder, inside an expanded branch or with no filter matches. Plain text
does nothing when Twyx receives this shortcut. Check the paths and select **Copy** or **Move** to proceed.
Cancel is selected first. Twyx copies unless Windows explicitly requests a move. A conflict blocks the whole
batch before writing. Twyx never overwrites, merges or renames pasted items. Switching panes, tabs or folders
while Twyx prepares the review cancels the pending paste, even if you switch back.

You can paste copies again. A move requires a readable Windows clipboard version. If Windows cannot provide
it, try pasting again. After moving, Twyx removes completed items from the cut list only if the clipboard
is unchanged. After an interruption, Twyx checks the remaining originals before updating the list and
excludes confirmed missing or replaced sources. Check the report before retrying in a folder without
conflicts. If the contents of a partially moved folder have changed, review the remaining originals and
cut them again.

If Twyx cannot verify or update the list, it warns you and remembers completed items for that clipboard
version in this session. If the update left the clipboard empty,
choose **Restore cut** in the report to put only the remaining items back. Twyx checks the originals and
restores the list only if the clipboard is still empty and unchanged. Otherwise, select the remaining
originals again before pasting elsewhere. Explorer handles pastes in its own windows. Refresh Twyx with
`Ctrl+R` to see those changes.

**Terminal shortcuts.** In the tested WezTerm and Windows Terminal profiles, `Ctrl+C` copied selected
terminal text. Clear the terminal selection first or use `F8` as configured below. Without a text selection,
`Ctrl+C` reached Twyx. `Ctrl+X` reached Twyx with or without a selection. Both profiles intercepted `Ctrl+V`
in either case. Windows Terminal could insert paths into the filter. Press `Esc` to clear it.
To keep the defaults and add tested alternatives, set these entries under `keybindings` and restart Twyx.

```json
{
  "copyFiles": ["Ctrl+C", "F8"],
  "cutFiles": ["Ctrl+X", "F9"],
  "pasteFiles": ["Ctrl+V", "F10"]
}
```

Text fields retain native editing and `Ctrl+V` remains Page Down in dialog lists when delivered.

### Pinned folder tabs

Each pane shows its pinned folders beside the drive selector. On normal exit, Twyx saves changes to both panes in
`tabs.json` beside [`settings.json`](#settings-location-and---reset-keybindings). The file appears only after you
keep a pin. Closing the last tab clears that side's saved list. A crash leaves the last successful save in place.

On startup, each pane opens its first pinned folder or the launch directory if it has no pins. Focus starts on the
left. Twyx restores the order, labels, home paths and intentional duplicates. Other folders load when you first
select their tabs. If a folder is unavailable, you can switch tabs, close it or retry with `Alt+Home`. A file that
has replaced a folder will never launch during restoration. Working directories, active tab, cursor, scroll position,
expanded branches, filter, sort order and marks last only for the current session.

Twyx keeps the original home path in `tabs.json` and resolves `.` and `..` for navigation. Only absolute drive and
UNC paths are supported. When pinning a folder, Twyx replaces control characters and line separators in its label
with spaces and uses `Folder` if the label would be blank. Twyx warns you if you try to pin a path containing
an unpaired UTF-16 surrogate and keeps your other pins.

Panes and confirmation dialogs show unpaired surrogates as `<U+D800>` or similar markers. These markers appear
only on screen. If a name or path cannot be edited safely, Rename, Copy, Move and Go to path leave the field
empty and prompt you to enter a value. If completion fails, edit the path or choose another match.

If Twyx cannot read or validate `tabs.json`, it warns you and skips saving tabs for that session. If another
instance changes the file, Twyx keeps that version and reports the conflict on exit. A settings parse error
does not hide saved tabs. Favorites and `--reset-keybindings` leave `tabs.json` alone.

- **Pinning (`Alt+P` / `keybindings.pinTab`):** Pins the active pane's currently open root directory (ignoring cursor position inside expanded branches, empty lists, `[..]`, filter matches, or background branch loads; waits while a root directory read is in flight). The first pin turns the existing view into a single tab without re-reading disk; each additional pin appends a new tab at the end inheriting the active tab's sort order with a clean selection, filter, and mark set. Duplicate paths and labels are allowed.
- **Switching (`Ctrl+Alt+Left` / `Ctrl+Alt+Right`)** cycles through tabs on the active side only, wrapping around and reusing previously opened views. `Tab` switches panes while preserving each side's selected tab.
- **Home (`Alt+Home` / `keybindings.goToTabHome`):** A tab's home path and label are fixed when pinned (`C:\temp` keeps the label `temp`, `C:\` uses `C:\`, `\\server\share\` uses `share`). Navigating into subfolders, parents, drives, Go to path, or favorites freely changes the tab's working directory; `Alt+Home` returns the selected tab to its pinned home directory (and does nothing if the tab is already healthy at home with no transition in flight).
- **Closing (`Alt+W` / `keybindings.closeTab`):** Closes the selected tab and selects the neighbor to the right (or left when closing the last tab), cancelling any in-flight reads or sorts belonging to the closed tab. Closing the only remaining tab hides that side's tab bar and stays in the current directory without re-reading disk. Marks in hidden tabs never participate in operations started from the active tab, and Copy/Move (`F5`/`F6`) always target the visible tab of the opposite pane.

### Favorite folders

Twyx stores a shared ordered list of favorite folders in `favorites.json` beside `settings.json` (following the same `portable` → `TWYX_CONFIG_DIR` → `%APPDATA%\Paelyx\Twyx` precedence without falling back on resolution errors). Running `--reset-keybindings` never opens or modifies `favorites.json`, and parse errors in `settings.json` do not hide valid favorites.

- **Adding (`Ctrl+Shift+D` / `keybindings.addFavorite`):** Resolves the target from the cursor immediately while ignoring marks (including hidden marks). Folders (including expanded branches) add their full path, files (including nested branch files) add their parent folder, and `[..]` or an empty unfiltered directory adds the active pane's current path. Loading, root errors, status rows, context ancestors, and zero filter matches do nothing. Default names preserve case, spaces, dots, and Unicode (drive roots use `C:\`, UNC share roots use `share`). Adding an equivalent path reports `Already in favorites` and preserves its position and custom name.
- **Managing (`Ctrl+D` / `keybindings.showFavorites`):** Opens the shared list for the active pane. Duplicate display names for different paths are allowed without automatic numbering, while duplicate equivalent paths in `favorites.json` are rejected without modifying the file. Concurrent edits from another Twyx session are detected as conflicts instead of silently overwriting saved entries. Opening requires an effective `dialogCancel` shortcut in `Favorites list`. Press `Enter` (`openFavorite`) to open the selected folder in the active pane only (bookmarks pointing to files or missing folders fail with an error without modifying either pane). Press `F2` (`renameFavorite`) to edit the display name inline while keeping the path visible; empty, whitespace-only, and multiline names are rejected, while Windows filename restrictions (such as `:`) do not apply to bookmark labels. Confirming an unchanged name skips writing, and `Esc` cancels the draft before closing the list on a second `Esc`. Press `Del` (`removeFavorite`) to remove only the bookmark entry—folders and files on disk are never touched. On narrow windows, the selected path wraps below the list even when `showFullPath` is disabled; when it overflows the detail area, press `Tab` (`dialogNextControl`) to scroll the full path.

### Go to path

Press `Ctrl+L` to select the active pane's path. Type or paste a drive path, a UNC path, or a relative path such as `..\Docs`. You can paste a path enclosed in double quotes, including one copied with Windows Explorer's **Copy as path**. Relative paths start at the pane's open directory, even when the cursor is inside an expanded branch.

With the path selected, press `←` or `Home` to edit from the start, or `→` or `End` to append to it.

Use `↑` and `↓` to highlight a matching folder. For longer lists, the counter shows your position and `PageUp` / `PageDown` move by one page. `Tab` completes its name and adds a trailing `\` so you can keep typing. For example, if `Projects` is the only match, `C:\Pro` becomes `C:\Projects\`.

`Enter` uses the text in the field. If you press `Tab` and immediately press `Enter`, Twyx finishes the completion first. With no matches, it uses the original text. For a file, Twyx opens its parent and scrolls the file into view without launching it. If the path is invalid or inaccessible, correct it in place. `Esc` closes the field without changing either pane or cancelling a background operation.

Change `keybindings.goToPath` in `settings.json` to reassign the shortcut, or set it to `null` to disable it. If an older configuration already uses `Ctrl+L` for another command, Twyx keeps that binding and warns that Go to path is unbound.

### Other dialogs and pane settings

In dialogs with buttons, use `Tab` or `Shift+Tab` to move between controls. When a button has focus, use `Left` or `Right` to cycle through the buttons and `Enter` to activate the highlighted one. In text fields, the arrows move the caret.

Each pane displays `Name`, `Type` (file extension after the last dot, preserving case; empty for folders and extensionless files such as `.gitignore`, `README`, or `name.`), `Date` (local creation date formatted as `yyyy-MM-dd`, sorted by full UTC timestamp), and `Size` (decimal units: `B` below 1,000 bytes, `KB` from 1,000, `MB` from 1,000,000 through 1,000,000,000, and `GB` above 1,000,000,000; up to two decimal places without trailing zeros; empty for folders). When a pane narrows, `Type`, then `Date`, then `Size` hide automatically while keeping names and tree indentation visible. Sort order is per pane, starts at `Name ↑`, resets to each column's initial direction when switching columns, toggles on repeat presses, and sorts each expanded branch's immediate children without re-reading disk.

In a copy or move dialog, press `F3` to see the full resolved destination. In a rename or creation dialog, `F3` shows the parent folder. Press `Esc` to return to the input field. If a move stops with many originals remaining, use `Tab` to reach the list and the Prev and Next buttons.

Copy and cross-volume move stop before writing if a folder has alternate data streams. Twyx cannot preserve those folder streams yet.

### Customizing keybindings, shortcut help, and recovery

Each action under `keybindings` accepts:
- A single shortcut string (for example `"F10"` or `"Ctrl+N"`),
- A non-empty ordered array of shortcut strings (for example `["F4", "Ctrl+H"]`; the first active shortcut appears in short hints and all active shortcuts appear in `F1` help), or
- `null` to disable the action completely and remove its hints.

Omitted actions inherit their defaults from the shipped [settings.json](src/Paelyx.Twyx.Host/settings.json). Rebinding or disabling an action removes its previous trigger in that context. Shortcuts are resolved per input context (pane, drive selector, dialog buttons, dialog text fields, Go to path, and scrollable lists), so the same key can be used in independent contexts (such as `Enter` in a pane and in a dialog). Ordinary text input and native caret editing remain protected in text fields.

When conflicts occur in an overlapping context:
- If an explicit user binding conflicts with an inherited default (for example, an older configuration with `"newFile": "Alt+N"` conflicting with the inherited `sortByName` default `Alt+N`), Twyx keeps the explicit binding, skips only the disputed inherited shortcut, and displays a warning naming the context, key, both action IDs, and how to fix or reset.
- If two explicit bindings claim the same key in the same context, that key is disabled for both actions in that context (while keeping any non-conflicting secondary shortcuts and non-overlapping contexts) with a warning.
- Invalid individual action values leave only that action unbound with a warning.

Press `F1` (`keybindings.showKeybindings`) from panes, the drive selector, or dialogs to open the scrollable Keyboard Shortcuts help window, which reflects your effective resolved bindings and remains accessible even when `ui.showKeyHints` is `false`. Close it with `dialogCancel` (`Esc` by default) or by focusing the `Close` button and activating it (`dialogActivate`).

### Settings location and `--reset-keybindings`

Both interactive startup and CLI recovery resolve the settings file using the same precedence without falling back on error:
1. If a `portable` file exists beside the Twyx executable, Twyx uses `settings.json` in that directory and ignores `TWYX_CONFIG_DIR`.
2. Otherwise, if `TWYX_CONFIG_DIR` is set and non-empty, it must be an absolute directory path and Twyx uses `<TWYX_CONFIG_DIR>\settings.json`.
3. Otherwise, Twyx uses `%APPDATA%\Paelyx\Twyx\settings.json`.

If the selected file is missing on startup, Twyx creates it from the shipped defaults (including the marking shortcuts `toggleMark`, `toggleMarkAndAdvance`, `toggleMarkAndRetreat`, `markAll`, and `clearMarks`). Existing files (including portable `settings.json` beside the executable) are never overwritten on interactive startup: explicit bindings such as `"toggleMarkAndAdvance": "Insert"` remain intact, while omitted actions (such as `toggleMarkAndRetreat` in an older file) automatically inherit their shipped defaults, or can be remapped/disabled per action. To switch an existing or portable `settings.json` from `"toggleMarkAndAdvance": "Insert"` to `Shift+Down` while keeping all other custom keybindings, `ui`, and `colors`, change `"toggleMarkAndAdvance"` to `"Shift+Down"` or remove that property so it inherits the shipped default. Top-level sections (`keybindings`, `ui`, `colors`) are validated independently: an error in one section falls back only that section while preserving valid settings in sibling sections, and unknown top-level properties are ignored with a warning. Malformed JSON, duplicate properties, or an unsupported `schemaVersion` fall back to built-in defaults with a warning.

To restore all default shortcuts from the command line (even if navigation or quit have been disabled or `keybindings` contains invalid values):

```powershell
twyx --reset-keybindings
```

`--reset-keybindings` runs before launching the TUI, atomically replaces the entire root `keybindings` section with the shipped defaults (removing all custom keybindings, or creating `settings.json` if absent), preserves `ui`, `colors`, comments, trailing commas, and unknown properties, prints the absolute path of the updated file to `stdout`, and exits with code `0`. It accepts valid JSON objects with `schemaVersion: 1` and preserves the original encoding for UTF-8 and BOM-marked UTF-16 or UTF-32 files.

Errors before replacement leave the original file untouched. If replacement is interrupted, Twyx attempts to restore the displaced file without overwriting a concurrent save. If verification fails after replacement, the reset may already be active. On failure, Twyx exits nonzero and prints diagnostics to `stderr`. Check `settings.json` and any reported backup paths for recent edits before retrying. Run `twyx --help` to view CLI usage.

Both `F7` (`newFolder`) and `Ctrl+N` (`newFile`) create inside `SelectedEntry.ParentPath ?? Active.Path`. Set `ui.showKeyHints` to `false` to hide shortcut hints and reclaim the bottom row for the file lists while keeping status, progress, Go to path match counters, and `F1` help available.

### Rounded highlights

In WezTerm, the active file row and both highlighted drives keep their rounded ends while a dialog is open.
Twyx also rounds the selected drive, focused list row or button, and selected Go to path suggestion.
When a text field has a highlighted action such as Copy, that button has rounded ends immediately.
An underline indicates keyboard focus on the button. The corners use transparent images and need no special font.
Windows Terminal and other terminals use plain highlights by default. Text carets and selections stay unchanged.

To turn rounding off, set `$env:TWYX_CURSOR_STYLE = 'plain'` in PowerShell before starting Twyx.
For a terminal and font that display single-cell Powerline symbols, try `$env:TWYX_CURSOR_STYLE = 'powerline'`.
Twyx keeps plain edges when space is tight or a Powerline symbol would cover a mark.
Run `Remove-Item Env:TWYX_CURSOR_STYLE` to restore automatic selection for the next launch.

### Colors

Both panes colorize entry names by category and use muted colors for metadata columns. All ten keys live under `colors` in `settings.json` as `#RRGGBB` hex strings (case-insensitive):

| Key | Default | Applied to |
| --- | --- | --- |
| `directory` | `#D6C990` | Any folder (including dot-prefixed names like `.github` and folders with extensions like `build.zip`) |
| `source` | `#A6BFA1` | `.cs`, `.csproj`, `.sln`, `.slnx` |
| `configuration` | `#A3BBD8` | `.json`, `.yaml`, `.yml`, and exact file names `.editorconfig` and `.gitignore` |
| `executable` | `#E9BF83` | `.exe`, `.ps1`, `.cmd`, `.bat` |
| `archive` | `#D59B98` | `.zip`, `.7z`, `.rar` |
| `media` | `#DDAFA6` | `.png`, `.jpg`, `.mp3`, `.mp4` |
| `default` | `#E0DDD5` | All other files (including documents, text, and extensionless files) |
| `type` | `#9A948C` | `Type` column values |
| `date` | `#B0ABA2` | `Date` column values |
| `size` | `#C6C1B8` | `Size` column values |

Name and extension matching is case-insensitive and uses the original entry name even when clipped or when `Type` is hidden. Tree markers and inline branch labels (such as `Loading…`) keep the standard UI text color. Entries whose name starts with `.` or that have the Windows `Hidden` attribute have their effective name color dimmed once to 85% per RGB channel (rounded to the nearest integer); `type`, `date`, and `size` are not dimmed. The selected row in the active pane always keeps the uniform cursor highlight (`#10131A` text on `#F4E3A1`) across its full width.

Both the `colors` section and individual keys are optional and merge over the defaults. Invalid RGB values, `null`, or unknown keys under `colors` show an English warning and fall back only the `colors` section to built-in defaults while preserving valid `keybindings` and `ui` settings without modifying the file. Minimal example overriding only folder names:

```json
{
  "schemaVersion": 1,
  "colors": { "directory": "#80C8FF" }
}
```

## Build and publish releases

Use the .NET 10 SDK and PowerShell 7.3 or later on Windows. Choose a new or empty output directory.

```powershell
./scripts/publish.ps1 -Version 0.1.0-beta.1 -OutputDirectory ./artifacts/beta
./scripts/verify-assets.ps1 -Directory ./artifacts/beta
./artifacts/beta/twyx-win-x64.exe --version
```

The default build creates both EXEs, both portable ZIPs and one manifest. To build just one architecture,
add `-Runtime win-x64` or `-Runtime win-arm64` to both scripts. Cross-builds check the PE header and package
contents. The release workflow also runs each EXE and its extracted copy on matching hardware.

1. In **Actions → Release → Run workflow**, select the intended commit's branch and enter a version without
   the leading `v`, such as `0.1.0-beta.1`. Download the verified `twyx-release` artifact. Manual runs never publish.
2. Check both WezTerm and Windows Terminal. Launch from a temporary working directory with isolated settings,
   switch panes, enter a test folder and go back. Quit, check that the PowerShell cursor returns and type a command.
   Verify that upgrading an existing portable copy preserves custom settings.
3. Tag the tested commit, for example `git tag v0.1.0-beta.1 <commit>` followed by
   `git push origin refs/tags/v0.1.0-beta.1`. Tags use `vMAJOR.MINOR.PATCH` with optional `-alpha.N`, `-beta.N`
   or `-rc.N`. Use decimal integers without leading zeros. A stable tag such as `v0.1.0` updates Latest.
   Pre-releases leave the latest stable version unchanged.
4. The tag run repeats CI, verifies the packages and checks the remote tag before staging and publishing.
   Inspect the five uploaded assets and the version-specific guide link on the release page.

If publication fails, check the tag, run logs and Releases page. With no draft or published release, rerun the
failed jobs for the same commit. For an incomplete draft, verify it belongs to this run, save any manual notes,
then discard only that unpublished draft, keep the tag and rerun. A rerun refuses to replace an existing release.
For code fixes or corrections to a published build, use a new version and tag. Never move a published tag.

## Architecture

Run Twyx with `./run.ps1` from PowerShell 7. The executable remains in [Host](src/Paelyx.Twyx.Host/Program.cs), which connects the following projects.

- [Application](src/Paelyx.Twyx.Application) owns navigation, pane state, file operation rules, and the contracts for external operations.
- [FileSystem](src/Paelyx.Twyx.FileSystem) reads directories, implements file operations and Recycle Bin integration via System.IO and Windows APIs, and translates failures into application errors.
- [Terminal](src/Paelyx.Twyx.Terminal) maps keyboard input to commands, validates keybindings, and renders both panes, dialogs, progress, and key hints with Terminal.Gui.

Both adapters depend on Application. Application has no project or package dependencies.

## Tests

Run all tests with `dotnet test Paelyx.Twyx.slnx -c Release`. [CI](.github/workflows/ci.yml) runs the two projects in parallel. To run either suite locally, use the corresponding command.

| Suite | Command |
| --- | --- |
| Unit | `dotnet test tests/Paelyx.Twyx.Host.Tests -c Release` |
| Integration | `dotnet test tests/Paelyx.Twyx.IntegrationTests -c Release` |

After both suites pass, the GitHub Actions run summary shows combined coverage. Download the `test-coverage` artifact for the Cobertura XML report.

## Benchmarks

The [navigation latency benchmark](benchmarks/latency/README.md) compares Twyx with Yazi in WezTerm on Windows. Use `--baseline` to include an earlier Twyx build in the same run.

## Linking pull requests to issues

For issue #42, use a branch such as `feature/42-navigation` or `fix/42-input`.
When you open, reopen, or retarget a pull request to `main` from this repository, GitHub Actions appends `Closes #42` to the description if the issue is open and the PR has no closing links.
GitHub closes the issue when the PR merges. For partial work, remove the closing line before merging.

## Optional Git hook

Run `git config --local core.hooksPath .githooks` to enable the commit message hook in this clone.
On a branch such as `infra/1-ci-init`, it prefixes the subject with `[1]` and leaves existing issue prefixes and Git autosquash markers intact.
