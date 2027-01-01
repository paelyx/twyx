# Configure Twyx for Windows

Use this guide when a user asks about Twyx settings or shortcuts. For questions, read the current settings and
explain the effective behavior. For changes, edit only the requested values in the active `settings.json`.
Use the guide for the installed release. The portable package also includes `settings.example.json` with that
release's defaults. A standalone executable works without the example file.

## Find the active file

Identify the executable the user actually launches. If several copies are plausible, ask which one to configure.
Use its directory and the user's launch environment. The shell's working directory does not select the settings file.

Apply the first matching rule, just as Twyx does on startup and during shortcut recovery.

1. A file named `portable` beside the executable selects `settings.json` beside that executable.
   The portable ZIP includes this empty, extensionless marker. Twyx ignores even an invalid `TWYX_CONFIG_DIR` here.
2. With no marker and a nonempty `TWYX_CONFIG_DIR`, use `<TWYX_CONFIG_DIR>\settings.json`.
   The variable must contain a fully qualified directory path.
3. Otherwise use `%APPDATA%\Paelyx\Twyx\settings.json` in the user's roaming application data folder.

If marker detection, path resolution, reading or creation fails, stop and report the problem. Never try another location.
Interactive startup warns and uses in-memory defaults on these failures. Leave the marker and environment unchanged.
If the user expects portable mode but the marker is missing, clarify before editing a shared profile.

## Make a minimal change

1. Read the selected file. If it is missing, first interactive launch creates it from embedded defaults.
   To configure before first launch, create a new UTF-8 file with `{"schemaVersion": 1}` and the requested overrides.
   Use create-only mode. Treat `settings.example.json` as a read-only reference. Upgrades can replace it.
2. Check the current values, including inherited defaults, and look for conflicts in every affected context below.
   If a shortcut is taken, explain what would stop working and offer a free alternative. Keep a way to quit,
   cancel dialogs and open help unless the user specifically requests otherwise.
3. Patch the existing properties in place. Add missing sections only as needed. Preserve comments, formatting,
   encoding, unknown properties and unrelated shortcuts. If the file changed during editing, re-read it before saving.
4. Re-read the result, validate it against the rules below and compare the changes with the request.
   Report the absolute file path, old and new values, any unresolved warnings and how to undo the edit.
5. Changes take effect on the next launch. Let the user finish any background operations before restarting.
   Check startup warnings and open Keyboard Shortcuts (`showKeybindings`, normally `F1`) to verify effective bindings.
   Verify destructive commands through help without executing them. Say which checks you actually performed.

### Example

“Add Insert to mark and move down, and make folders light blue.” Starting from the defaults, the following
minimal file keeps `Shift+Down` as the primary shortcut. In an existing file, append `Insert` to the current
shortcuts if absent and change only `colors.directory`. If the action is disabled, use `"Insert"` alone.

```json
{
    "schemaVersion": 1,
    "keybindings": {
        "toggleMarkAndAdvance": ["Shift+Down", "Insert"]
    },
    "colors": {
        "directory": "#80C8FF"
    }
}
```

For “replace Shift+Down with Insert”, use `"toggleMarkAndAdvance": "Insert"` if it was the only shortcut.
To restore the shipped binding for this action, remove just its property. To disable it, set it to `null`.

## Settings and validation

The root must be a JSON object with integer `"schemaVersion": 1`. Property names and action IDs are case-sensitive.
The three optional sections are `keybindings`, `ui` and `colors`. Omitted values inherit embedded defaults.
Comments and trailing commas are allowed. Never add duplicate properties.

- Malformed JSON, duplicate properties, a non-object root or a missing or unsupported version cause a warning
  and whole-file fallback to defaults. Preserve the file and explain the error before attempting a repair.
- A non-object section falls back independently. An unknown or invalid member of `ui` or `colors` resets that
  entire section in memory. Unknown root properties and unknown action IDs are ignored with warnings.
- An invalid individual binding leaves that action unbound with a warning. Startup leaves existing files intact.

### Interface and colors

| Property | Default | Effect |
| --- | --- | --- |
| `ui.showKeyHints` | `true` | Show the bottom shortcut bar. Hiding it keeps status, progress and help available. |
| `ui.typeToFilter` | `true` | Start a name-prefix filter when typing unbound printable text in a pane. |

Use JSON booleans for both switches. Each `colors` value must be a quoted `#RRGGBB` string, in either letter case.

| Key under `colors` | Default | Applies to |
| --- | --- | --- |
| `directory` | `#D6C990` | All folder names |
| `source` | `#A6BFA1` | .cs, .csproj, .sln, .slnx |
| `configuration` | `#A3BBD8` | .json, .yaml, .yml and the names .editorconfig and .gitignore |
| `executable` | `#E9BF83` | .exe, .ps1, .cmd, .bat |
| `archive` | `#D59B98` | .zip, .7z, .rar |
| `media` | `#DDAFA6` | .png, .jpg, .mp3, .mp4 |
| `default` | `#E0DDD5` | Other file names |
| `type` | `#9A948C` | Type column |
| `date` | `#B0ABA2` | Date column |
| `size` | `#C6C1B8` | Size column |

Matching ignores case. Hidden and dot-prefixed names are dimmed. The active cursor has its own fixed highlight.
This schema has no settings for custom file categories, fonts, backgrounds, cursor or dialog colors, column layout,
initial sort order, startup folders, confirmation rules, macros or new commands. Explain unsupported requests
without adding speculative properties.

Twyx rounds navigation highlights when `TERM_PROGRAM` is `WezTerm` and `WT_SESSION` is empty. Other terminals use plain
highlights by default. To override this for the next launch, set the PowerShell environment variable
`$env:TWYX_CURSOR_STYLE = 'plain'` or use `'powerline'` if the font supports single-cell Powerline caps.
Keep this variable out of `settings.json`. Run `Remove-Item Env:TWYX_CURSOR_STYLE` to restore automatic selection.

## Shortcut syntax and conflicts

Each property under `keybindings` replaces that action's complete binding across its supported contexts.

- Use one string, a nonempty ordered array of distinct strings, or `null` to disable. Arrays give alternatives.
  Short hints use the first active shortcut. Help lists active shortcuts. There are no multi-step sequences.
- Join one key and optional modifiers `Ctrl` (or `Control`), `Alt`, `Shift` with `+`, as in `Ctrl+Shift+A`.
  Tokens ignore case. Each modifier may appear once. Duplicate equivalents such as `Del` and `Delete` invalidate an array.
- Keys are `A`–`Z`, `0`–`9`, `[`, `]`, `F1`–`F12`, `Up`, `Down`, `Left`, `Right`, `Home`, `End`, `PageUp` (`PgUp`),
  `PageDown` (`PgDn`), `Insert` (`Ins`), `Del` (`Delete`), `Backspace`, `Enter` (`Return`), `Tab`, `Space` and `Esc` (`Escape`).
- Commands use physical keys across keyboard layouts. Typed text follows the current layout. AltGr text stays text.
  In text fields and Go to path, Twyx skips bindings reserved for typing or native editing and warns.

Compare shortcuts **per context**. An explicit shortcut wins over an inherited default with a warning.
If two explicit actions claim a shortcut, Twyx disables that shortcut for all claimants in the shared context
and warns. Other shortcuts and contexts survive. Every binding written in the file counts as explicit,
including unchanged values in a file created on first launch.

For example, assigning `Alt+N` to `newFile` conflicts with `sortByName` in the pane and filter.
If the file still contains `"sortByName": "Alt+N"`, neither command gets that key. If `sortByName` is omitted,
`newFile` gets the key and sorting by name loses its default shortcut.
Reusing `Ctrl+N` to create a file in a pane and scroll down in a dialog list works because the contexts are separate.

## Default shortcuts by context

### General

| Default | Action ID | Effect and scope |
| --- | --- | --- |
| `F1` | `showKeybindings` | Show shortcuts in panes, filters, drive selection and dialogs |
| `Ctrl+Q` | `quit` | Exit from a pane, filter or drive selector. A running operation prompts first. |
| `Alt+1` | `selectLeftDrive` | Focus the left drive selector from a pane, filter or either selector |
| `Alt+2` | `selectRightDrive` | Focus the right drive selector from a pane, filter or either selector |

### Pane and active filter

| Default | Action ID | Effect |
| --- | --- | --- |
| `Up` | `moveUp` | Move up one row |
| `Down` | `moveDown` | Move down one row |
| `Home` | `moveHome` | Jump to the first selectable row |
| `End` | `moveEnd` | Jump to the last selectable row |
| `PageUp` | `pageUp` | Move up one page |
| `PageDown` | `pageDown` | Move down one page |
| `Tab` | `switchPane` | Switch panes, preserving each filter |
| `Enter` | `open` | Enter a folder, follow [..] or run the Windows default action for a file |
| `Ctrl+Right` | `openInRightPane` | From the left pane, open the focused folder or reveal the focused file (without launching) in the right pane, keeping focus |
| `Ctrl+Left` | `openInLeftPane` | From the right pane, open the focused folder or reveal the focused file (without launching) in the left pane, keeping focus |
| `Alt+[` | `historyBack` | Go back in the active tab's session folder history |
| `Alt+]` | `historyForward` | Go forward in the active tab's session folder history |
| `Right` | `expand` | Expand a folder inline. On a matching folder this clears the filter. |
| `Left` | `collapse` | Collapse a branch. Bound but inactive while filtering. |
| `Shift+Left` | `collapseAll` | Collapse all expanded branches and clear the filter if any collapse |
| `Ctrl+Up` | `branchUp` | Jump to the previous expanded branch |
| `Ctrl+Down` | `branchDown` | Jump to the next expanded branch |
| `Ctrl+R` | `refresh` | Refresh the pane or retry a failed refresh |
| `Alt+N` | `sortByName` | Sort by name, initially A to Z |
| `Alt+T` | `sortByType` | Sort by extension, initially A to Z |
| `Alt+D` | `sortByDate` | Sort by creation date, newest first |
| `Alt+S` | `sortBySize` | Sort by size, largest first |
| `Shift+Down` | `toggleMarkAndAdvance` | Toggle the mark and move to the next eligible row |
| `Shift+Up` | `toggleMarkAndRetreat` | Toggle the mark and move to the previous eligible row |
| `Ctrl+A` | `markAll` | Mark eligible entries in the current view, including off-screen matches |
| `Ctrl+Shift+A` | `clearMarks` | Clear all marks in this pane, including hidden marks |
| `Alt+P` | `pinTab` | Pin the active pane's current directory as a tab |
| `Ctrl+Alt+Left` | `previousTab` | Switch to the previous pinned tab in the active pane (wraps around) |
| `Ctrl+Alt+Right` | `nextTab` | Switch to the next pinned tab in the active pane (wraps around) |
| `Alt+Home` | `goToTabHome` | Return the selected tab to its pinned home directory |
| `Alt+W` | `closeTab` | Close the selected tab in the active pane |
| `Ctrl+L` | `goToPath` | Enter a folder path or locate a file without launching it |
| `Ctrl+D` | `showFavorites` | Open the shared favorite folders list |
| `Ctrl+Shift+D` | `addFavorite` | Add the folder under cursor (or focused file's parent, or current dir on `[..]` / empty) to favorites |
| `F2` | `rename` | Rename the focused item |
| `F5` | `copy` | Copy to the other pane's directory by default |
| `F6` | `move` | Move to the other pane's directory by default |
| `F7` | `newFolder` | Create a folder |
| `Ctrl+N` | `newFile` | Create an empty file |
| `Ctrl+C` | `copyFiles` | Copy marks or the focused item to the Windows clipboard |
| `Ctrl+X` | `cutFiles` | Cut marks or the focused item for a later move |
| `Ctrl+V` | `pasteFiles` | Review and paste files into the open folder of the active tab |
| `Alt+Shift+C` | `copyFullPath` | Copy the focused item's full path to the clipboard (ignores marks) |
| `Ctrl+Shift+C` | `copyName` | Copy the focused item's name, including extension, to the clipboard (ignores marks) |
| `Del` | `recycle` | Ask to move items to the Windows Recycle Bin |
| `Shift+Del` | `deletePermanently` | Ask to delete items permanently, bypassing the Recycle Bin |

Repeat a sort command to reverse its direction. Copy, move and both deletion commands target **all marks in the active
pane**, including hidden marks. With no marks they target the focused item. Keep the two deletion actions distinct.
Opening an executable or script may run it.

Each pane tab keeps its own session-only folder history (up to 100 visits including the current folder,
not saved to `tabs.json`). Going back or forward restores the saved selection and scroll position. An unavailable
visit shows the pane error, leaves the current view intact, and removes only that failed entry so the next
press skips past it. To remap history without resetting other settings, add or edit only `historyBack` and
`historyForward` inside `keybindings` and restart Twyx:

```json
{
    "schemaVersion": 1,
    "keybindings": {
        "historyBack": ["F8", "Alt+B"],
        "historyForward": "F9"
    }
}
```

On normal exit, Twyx saves changed pins in `tabs.json` beside the active `settings.json`. In portable mode,
keep both files when upgrading. Each side restores its own ordered list of labels and home paths, including duplicates.
Closing the last tab clears that side's list. Startup selects the first tab on each side and focuses the left pane.
An unpinned side opens the launch directory. Other tabs load on first selection. Use `goToTabHome` to return home
or retry an unavailable folder. Working paths, selection, cursor, scrolling, expanded branches, filters, sorting
and marks last only for the session. Hidden marks in other tabs stay outside the active tab's operations.
F5/F6 target the visible tab on the opposite side. Clipboard commands use only the active tab.

`copyFiles` and `cutFiles` include hidden marks after explicit review. They keep the originals and marks in place.
`pasteFiles` reads Windows file lists from Twyx or Explorer and ignores plain text. Review Copy or Move before
starting. The destination is the open folder, independent of the focused row, marks and filter. Conflicts block
the batch. A copy can be pasted repeatedly. A move requires a readable Windows clipboard version.
If the version is unavailable, try pasting again. A move removes completed items from an unchanged cut list.
After a partial move, Twyx verifies the remaining originals before updating the list and excludes confirmed
missing or replaced sources. If verification fails, check the report and cut the remaining originals again
before pasting in Explorer.
Switching panes, tabs or folders while the review loads cancels the pending paste. If items in a partially
moved folder were added, removed or replaced, review the remaining originals and cut them again.
If a failed update leaves the clipboard empty, **Restore cut** in the report puts only the remaining
items back after verifying the originals and checking that the clipboard is still empty and unchanged.
If the list cannot be restored, reselect the remaining items before pasting in another application or session.

In the tested WezTerm and Windows Terminal profiles, `Ctrl+C` copied selected terminal text and reached
Twyx only without a text selection. `Ctrl+X` reached Twyx in both cases. Both profiles intercepted `Ctrl+V`
with or without a selection. Windows Terminal could insert paths as filter text. Clear that filter with
`Esc`. Tested alternatives are `"copyFiles": ["Ctrl+C", "F8"]`, `"cutFiles": ["Ctrl+X", "F9"]` and
`"pasteFiles": ["Ctrl+V", "F10"]`. Check for existing bindings first. These actions have no effect on
text-field editing or `listPageDown`.

Twyx accepts absolute drive and UNC home paths in `tabs.json`. It resolves `.` and `..` for navigation and preserves
the stored spelling. Automatically generated labels replace control characters and line separators with spaces.
A blank label becomes `Folder`. If a path cannot be saved without losing characters, Twyx declines that pin
and displays a message. Other tabs can still be saved.

Twyx displays an unpaired UTF-16 surrogate as a marker such as `<U+D800>`. Keep these markers out of paths
in configuration files. Rename, Copy, Move and Go to path leave an uneditable starting value blank and prompt
for input. If Go to path cannot complete a name, edit the path or select another match.

If startup warns about an unreadable or invalid `tabs.json`, Twyx skips saving pins for that session. A concurrent
change to the file blocks a conflicting save and produces a warning on exit. Preserve the file when investigating.
Neither `--reset-keybindings` nor changes to `favorites.json` affect pinned tabs.

`copyFullPath` and `copyName` copy one plain-text line for the focused item without quotes, escaping, trailing separators, or newlines. They ignore marks and do nothing on `[..]`, status rows, context ancestors, or empty lists.
Some terminals (including WezTerm by default) intercept `Ctrl+Shift+C` to copy selected terminal text. Twyx keeps its default binding and normal terminal copying intact. When a terminal absorbs the shortcut, open Keyboard Shortcuts (`showKeybindings`, normally `F1`) from a pane or filter and activate `Copy path` or `Copy name`, or remap `copyName` under `keybindings`. Setting `copyFullPath` or `copyName` to `null` disables both the shortcut and its help button.

### Keys that change with filtering

| Default | Action ID | Scope and effect |
| --- | --- | --- |
| `Backspace` | `parent` | Unfiltered pane only. Go to the parent directory. |
| `Space` | `toggleMark` | Unfiltered pane only. Toggle a mark without moving. |
| `Esc` | `cancelOperation` | Unfiltered pane only. Request cancellation of the running operation. |
| `Backspace` | `filterBackspace` | Filter only. Remove the last character. |
| `Esc` | `filterClear` | Filter only. Clear the query and restore the earlier selection. |

Bound commands take priority over filter text. With defaults, `Space` inserts a space while filtering.
The first `Esc` clears the filter and a second can request operation cancellation.

### Drive selector

Both current drives use rounded ends when space and the terminal allow. During selection, the highlighted drive
has rounded ends and the previous drive on that side keeps square brackets if the selection moves away.
Plain mode shows `[C:]` for the current drive and `‹C:›` for the selected drive.

| Default | Action ID | Effect |
| --- | --- | --- |
| `Left` | `drivePrevious` | Highlight the previous drive |
| `Right` | `driveNext` | Highlight the next drive |
| `Enter` | `driveConfirm` | Open the highlighted drive root |
| `Esc` | `driveCancel` | Leave the selector without changing directories |
| `A`–`Z` | `driveA`–`driveZ` | Open that drive root immediately, e.g. `driveD` opens `D:\` |

Unmodified `1`–`9` highlight a drive by its position from the left. This built-in input has no action ID.
A configured selector command on that digit takes priority.

### Dialogs

Rounded highlights stay visible behind dialogs wherever the window leaves the edges uncovered.
The highlighted action for a text field has rounded ends while typing. The underline marks a focused button.

| Default | Action ID | Effect and scope |
| --- | --- | --- |
| `Tab` | `dialogNextControl` | Focus the next control from a button, field, list or overflowing favorites path |
| `Shift+Tab` | `dialogPreviousControl` | Focus the previous control from a button, field, list or overflowing favorites path |
| `Left` | `dialogPreviousButton` | Focus the previous button from a button |
| `Right` | `dialogNextButton` | Focus the next button from a button |
| `Enter`, `Space` | `dialogActivate` | Activate the focused button |
| `Enter` | `dialogSubmit` | Submit a dialog text field |
| `F3` | `showFullPath` | Preview a path or full review line where available, from a field, button or list |
| `Esc` | `dialogCancel` | Cancel or close any dialog, including Go to path |

### Go to path

This field uses its own commands alongside `dialogCancel` and `showKeybindings`.

| Default | Action ID | Effect |
| --- | --- | --- |
| `Up` | `goToPathPreviousMatch` | Highlight the previous matching folder |
| `Down` | `goToPathNextMatch` | Highlight the next matching folder |
| `PageUp` | `goToPathPageUp` | Move up a page of matches |
| `PageDown` | `goToPathPageDown` | Move down a page of matches |
| `Tab` | `goToPathComplete` | Complete the highlighted folder and append a backslash |
| `Enter` | `goToPathSubmit` | Use the path in the field |

### Favorites list

The Favorites dialog uses `favorites.json` beside `settings.json` (same path resolution, untouched by `--reset-keybindings`).
It shares list scrolling (`listUp`–`listEnd`), `dialogNextControl`/`dialogPreviousControl` (to focus an overflowing wrapped path), `showFullPath`, `dialogCancel` and `showKeybindings`. Inline renaming uses `DialogTextField` (`dialogSubmit`, `dialogCancel`, `showKeybindings`).
Opening the dialog requires an effective `dialogCancel` binding in `Favorites list`. Duplicate equivalent paths in `favorites.json` are rejected without modifying the file, and concurrent edits across sessions return a conflict instead of overwriting.
After a conflict, leave the rename field with `dialogCancel`. If the long path has focus, use `dialogNextControl`
to return to the favorites list. Reload from the list with `openFavorite` or close and reopen the dialog.

| Default | Action ID | Effect |
| --- | --- | --- |
| `Enter` | `openFavorite` | Open the folder in the active pane, retry a failed load or reload after a conflict |
| `F2` | `renameFavorite` | Rename the selected favorite inline without affecting disk |
| `Del` | `removeFavorite` | Remove the selected bookmark without affecting disk |

### Scrollable dialog lists and help

| Defaults in order | Action ID | Effect |
| --- | --- | --- |
| `Up`, `Ctrl+P`, `Shift+Up`, `Ctrl+Shift+P` | `listUp` | Move up |
| `Down`, `Ctrl+N`, `Shift+Down`, `Ctrl+Shift+N`, `Shift+Space` | `listDown` | Move down |
| `PageUp`, `Shift+PageUp` | `listPageUp` | Move up a page |
| `PageDown`, `Ctrl+V`, `Shift+PageDown` | `listPageDown` | Move down a page |
| `Home`, `Ctrl+Home`, `Shift+Home`, `Ctrl+Shift+Home` | `listHome` | Jump to the top |
| `End`, `Ctrl+End`, `Shift+End`, `Ctrl+Shift+End` | `listEnd` | Jump to the bottom |
| `Enter` | `listClose` | Close from the list where allowed. Batch review lists never confirm operations. |

## Recovery

Undo a single change by restoring its previous value or removing the property if it was previously absent.
For an explicit request to restore **all** shortcuts, run `.\twyx.exe --reset-keybindings` from the intended
portable installation directory. This is a write operation. Never use it to discover the path or validate a file.

The command replaces the entire `keybindings` section with defaults and preserves other sections.
It creates the full default file if missing. An existing file must be a valid schema version 1 object,
even when its bindings are invalid. Success prints the updated path and exits with code 0.
On a nonzero exit, inspect the diagnostic, current file and any reported backup before retrying.
