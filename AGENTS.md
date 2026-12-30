# Paelyx.Twyx

Twyx is a dual-pane terminal file manager inspired by Total Commander and Yazi. It targets Windows with PowerShell 7 in WezTerm, without WSL.

## Before every task

When the local, Git-ignored `.ai/docs/` directory is available, list it recursively and read every Markdown file in full before planning, editing or reviewing. Start with `.ai/docs/AGENTS.md` `.ai/docs/README.md` and `.ai/docs/refactoring.md`. Read the relevant task brief and plan in `.ai/<issue-number>/` or `.ai/mvp/tasks/` when present. Check the current request, issue and code against these notes.

Work in small increments. Apply only the parts of the refactoring plan relevant to the task. If a feature would add another responsibility to an already complex component, cover the existing behavior and extract that responsibility in a separate, behavior-preserving step. Keep unrelated cleanup out of scope. When a change completes or supersedes part of the local plan, update that section.

## Architecture

Use lightweight hexagonal architecture across four production projects. Discuss further project splits first.

- `Paelyx.Twyx.Application` owns pane state, commands, use cases, and file operation rules. Define ports next to the use cases that need them. Keep this project independent of the other Twyx projects, Terminal.Gui, disk I/O, and Win32.
- `Paelyx.Twyx.FileSystem` implements file system ports using System.IO and Windows APIs. Return application models and typed errors.
- `Paelyx.Twyx.Terminal` owns the Terminal.Gui lifecycle, keyboard mapping, rendering, and English UI messages. Send commands to the application and display its state.
- `Paelyx.Twyx.Host` is the executable and composition root. Keep startup and adapter wiring in `Program.cs`.

Each adapter references only `Application` among Twyx projects. Only `Host` references both adapters. Keep shared production build settings in `src/Directory.Build.props`.

Give each top-level type its own file named after the type. Reserve nested types for private implementation details.

Run `dotnet test Paelyx.Twyx.slnx -c Release`. Use `Paelyx.Twyx.Host.Tests` for unit tests of application and terminal behavior and `Paelyx.Twyx.IntegrationTests` for file system scenarios with temporary directories.

Use English throughout all tests. Use another language only when needed to verify how Twyx handles that language.

## User configuration guide

Review [the portable configuration guide](packaging/portable/AGENTS.md) whenever you change settings paths, portable mode,
the schema, defaults, keybindings, input contexts, validation, or reset behavior. Update it in the same PR to match
the runtime and the shipped `settings.example.json` derived from [the embedded defaults](src/Paelyx.Twyx.Host/settings.json).
Package only the user guide as `AGENTS.md` in both portable ZIPs. Keep these developer instructions out of release packages.

## Terminal behavior

- Use English only for all Twyx UI text, including menus, dialogs, prompts, status messages, and errors, regardless of system language. Preserve file names, paths, and user input in their original language.
- Keep both panes responsive during directory reads and file operations.
- Bind shortcuts to physical keys and modifiers across layouts. Preserve typed characters in text fields.
- Every new feature triggered by a keyboard shortcut must declare its default binding under `keybindings` in `src/Paelyx.Twyx.Host/settings.json`, register its action descriptor in `KeyActionCatalog`, and use the configured `CommandKeyBindings` for dispatch, hints, and `F1` help. Hardcoded shortcuts and fallback key combinations in code are prohibited.
- Test UI changes in WezTerm. Check shortcuts across EN/RU layout switches and verify that PowerShell regains its cursor and keyboard input on exit.
- For any change affecting navigation or the UI, follow the [responsiveness regression check](benchmarks/latency/README.md#checking-for-regressions). Save a Release baseline before editing, compare both builds in the same WezTerm series, and report the results. Fix reproducible slowdowns or lost steps before marking the change complete.

## File system safety

- Never test file operations against real user data.
- Never use the repository, home directory, Desktop,
  Documents or Downloads as test data.
- Every filesystem test must create its own isolated
  temporary directory using Directory.CreateTempSubdirectory().
- Generate all test files and directories programmatically.
- Keep all source and destination paths within the
  test-specific temporary directory.
- Never follow symbolic links or junctions during cleanup.
- Never perform recursive cleanup outside the exact
  temporary directory created by the test.
- Never manually test destructive operations outside
  a disposable test environment.
- Never disable sandbox restrictions to run tests.
- If a test requires elevated privileges or unrestricted
  filesystem access, stop and ask for approval.
