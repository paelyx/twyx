# Paelyx.Twyx

Before each task, read `F:/.ai/AGENTS.md` in full and follow its instructions. Report if unavailable. Keep shared rules there.

Twyx is a dual-pane terminal file manager inspired by Total Commander and Yazi. It targets Windows with PowerShell 7 in WezTerm, without WSL.

Work in small increments. When the local, Git-ignored `.ai/` directory is available, read `.ai/docs/README.md` and the relevant plan in `.ai/mvp/tasks/`.

## Architecture

Use lightweight hexagonal architecture within `Paelyx.Twyx.Host`. Discuss any project split first.

Give each top-level type its own file named after the type. Reserve nested types for private implementation details.

- The core owns pane state, commands, and file operation rules.
- Ports define the operations the core needs.
- Adapters handle terminal I/O, file system access, and Win32 calls.

## Terminal behavior

- Use English only for all Twyx UI text, including menus, dialogs, prompts, status messages, and errors, regardless of system language. Preserve file names, paths, and user input in their original language.
- Keep both panes responsive during directory reads and file operations.
- Bind shortcuts to physical keys and modifiers across layouts. Preserve typed characters in text fields.
- Test UI changes in WezTerm. Check shortcuts across EN/RU layout switches and verify that PowerShell regains its cursor and keyboard input on exit.
