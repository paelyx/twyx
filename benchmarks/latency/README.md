# Navigation latency

Run from the repository root in PowerShell 7 on Windows. The benchmark uses Python 3 (tested with CPython 3.14), Git, .NET 10, WezTerm and Yazi on PATH. It opens a dedicated WezTerm window and sets the initial size for that process only. Leave the window at 293 × 69 and avoid typing in it during the run.

```powershell
dotnet build Paelyx.Twyx.slnx -c Release
python benchmarks/latency/measure.py
```

## Checking for regressions

Before changing navigation or the UI, build the current Twyx code and save the entire Release directory. Record the baseline commit and any local changes. If editing has already started, build the pre-change revision in a separate worktree.

```powershell
dotnet build Paelyx.Twyx.slnx -c Release
if ($LASTEXITCODE) { throw 'Baseline build failed' }
$baseline = Join-Path $PWD "artifacts/baseline-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force artifacts | Out-Null
Copy-Item -LiteralPath 'src/Paelyx.Twyx.Host/bin/Release/net10.0' -Destination $baseline -Recurse
$baseline
```

After editing, run the comparison from the same PowerShell session. Use the saved Twyx build as the regression baseline. Yazi provides context.

```powershell
dotnet build Paelyx.Twyx.slnx -c Release
if ($LASTEXITCODE) { throw 'Candidate build failed' }
python benchmarks/latency/measure.py --baseline (Join-Path $baseline 'Paelyx.Twyx.Host.exe')
```

1. Verify that each Twyx run displays all 120 repeats one step at a time, with no gaps, jumps, duplicates or reversals, ending on `entry-146.txt`.
2. Compare the first press, median and p95 response for single steps and repeats, and intervals between redraws. Check movement and scrolling separately in each Twyx results JSON based on `list_rows`: `latency[25:66]` and `latency[66:145]` for 67 rows (pre-settings baseline or `showKeyHints: false`), `latency[25:65]` and `latency[65:145]` for 66 rows (`showKeyHints: true`, pre-drive-bar), or `latency[25:63]` and `latency[63:145]` for 64 rows (`showKeyHints: true` with drive bar and pinned `[..]` row in the test subfolder).
3. If the changed interaction falls outside the Down-key scenario, also measure it directly under comparable conditions. For example, time Tab and cursor movement in one pane while the other loads a large directory.
4. If timings worsen or runs disagree, repeat the paired series under similar load. Investigate slowdowns that persist beyond run-to-run variation. Report before and after values, the recordings directory and any checks that remain unverified.

Each series gets a new directory under `artifacts/measurements`. It contains the versions, executable paths, Terminal assembly hashes, run order, raw asciicasts, event times, CPU samples and parsed results. The cast headers contain the commands and actual dimensions. To reparse, run `python benchmarks/latency/report.py artifacts/measurements/<series>`.

### Mixed entries and colors

Run a second paired series when changing colors or ANSI output. Both Twyx builds must use the same palette, layout and sorting rules.

```powershell
python benchmarks/latency/measure.py --mixed --baseline (Join-Path $baseline 'Paelyx.Twyx.Host.exe')
```

This Twyx-only run creates 30 folders and 290 files of varying sizes and types, including dot-prefixed names and files with the Windows Hidden attribute. It sends 40 Down presses at 30 Hz, 20 Tab presses at 10 Hz, then 105 Down presses at 30 Hz. With 64 visible entry rows (`showKeyHints: true`, drive bar, and pinned `[..]` row), the first 23 presses after Tab still move inside the viewport and the final 82 scroll (the split follows `list_rows`).

The report checks the selected name and pane on every frame and compares the positions, characters and RGB colors written by each run with the first recording. It reports latency, bytes and the number of times the default background is set per frame, grouped by movement, Tab and scrolling. A color or layout change will fail the comparison by design.

For rounded highlights, run from WezTerm with `TWYX_CURSOR_STYLE` and `WT_SESSION` unset.
Check that the candidate casts contain OSC 1337 images.
The parser checks the pane masks at the selected row endpoints. Mixed runs record the expected drive style
for each build in `versions.json`. With default settings, every candidate Tab frame must include both drive mask
pairs at the corresponding four-cell slots before the parser compares the underlying bracketed text and RGB values.
Older recordings must use one consistent drive style across all 20 Tab frames.
The recorded byte count includes every mask. Scrolling keeps the masks in place when both edge cells stay unchanged.

## Reading the results

Each program runs twice on the same 320 empty files. After 2.5 seconds and a clock marker, the feeder sends 24 Down presses 163 ms apart. At 4.2 seconds from the first press it sends another Down, waits 250 ms and sends 120 more at 30 Hz. The first press is reported separately. The other 24 single steps include the press before the initial repeat delay.

Latency runs from the call to `WriteConsoleInputW` to the end of the matching redraw in `wezterm record`. Two markers align the clocks. This excludes the physical keyboard and display. Intervals exclude the initial repeat delay. Arrays show median, p95 and maximum in milliseconds, bytes or percent of one logical CPU. CPU uses process kernel plus user time during seconds 1–2.5, the repeat sequence and four seconds of idle time after movement stops. Short CPU samples can include JIT work and are subject to Windows accounting granularity.

The parser expects the default Twyx selection color, the fixture names, and Yazi's status counter and reverse-video selection. It tracks partial digit updates, skips preview and other non-list updates, and requires complete frames and a final selection of `entry-146.txt`. A jump assigns the first visible frame past a skipped position to that command. Check the missing and duplicate counts alongside the latency. If the format changes, inspect the raw recording before updating the parser. Performance thresholds are for local measurements only.

## Terminal.Gui compatibility

In 2.6.0, `Application.Create` accepts a time provider. During startup `ApplicationImpl` chooses a built-in component factory by driver name, bypassing `DriverDescriptor.CreateFactory`. The same limitation was present in 2.6.1-develop.39. Twyx keeps 2.6.0 and uses a .NET 10 `UnsafeAccessor` for the internal factory constructor in [TerminalGuiFactory](../../src/Paelyx.Twyx.Terminal/Runtime/TerminalGuiFactory.cs). This is a version-specific dependency. The dispatcher test exercises the constructor. Recheck it and the ANSI stream on every library upgrade. Replace this binding when public factory injection becomes available.

The Windows console reader waits on the input handle and cancellation. It reads up to 64 available events per `ReadConsoleInputW` call, expands combined key repeats and signals the UI after enqueueing. `ConsoleComponentFactory` uses the Terminal.Gui Windows input processor to distinguish `Ctrl+A` from `Ctrl+Shift+A`, which share a control character. Output and size detection still use the ANSI driver. An auto-reset event retains a wakeup while the UI is busy. The iteration handler waits up to 40 ms for resize and protocol polling, accounting for pending timers. A background Invoke wakes the loop when queued and again after the result is applied because timers run after drawing.

With Kitty keyboard support enabled in WezTerm, check Esc, Up and Down through the terminal window. The benchmark injects Windows input records directly and bypasses terminal keyboard encoding. Open each drive selector, highlight another drive and press Esc once. The original file cursor should return without a directory change. Pressing an arrow should move one row, releasing it should leave the cursor there, and holding it should still repeat.

For the Windows console reader, `PaneOutput` skips both Terminal.Gui's Kitty keyboard push and the matching pop. Even a zero-flags push can lose Esc and F1–F3 in WezTerm. Requesting event types can turn arrow releases into extra presses through ConPTY. Check F1 help, F2 rename, F3 path preview, Ctrl+A and Ctrl+Shift+A in both layouts after a Terminal.Gui upgrade.

`ConsoleInput` clears the character on native Esc presses before the ANSI parser so a quick second key stays separate. The converter in `ConsoleComponentFactory` restores it for Windows key mapping. Raw escape sequences without a virtual key still go through the ANSI parser.

For printable letters and digits without Ctrl or Alt, [ConsoleComponentFactory](../../src/Paelyx.Twyx.Terminal/Runtime/ConsoleComponentFactory.cs) keeps the virtual key and Shift state for shortcuts and passes the typed character to text fields through `Key.AssociatedText`. Terminal.Gui 2.6.0 has no public setter for the Windows processor's key converter. The factory uses `UnsafeAccessor` to wrap it. When upgrading Terminal.Gui, check whether public injection is available and run the [console input tests](../../tests/Paelyx.Twyx.Host.Tests/Terminal/Runtime/TerminalLoopTests.cs).

The window compares each pane with its last drawn state. Moving the highlight updates the old and new rows. Scrolling redraws one pane and clears only the previously occupied columns of each row. Separate pane clips keep the divider clean when Terminal.Gui marks the cell after a glyph dirty. Resizing or replacing the screen buffer rebuilds the frame. The output adapter filters unchanged cells before ANSI encoding and retries the entire buffer after a failed write. It skips redundant RGB commands within each UTF-8 write and forgets both colors after style changes. Overriding the driver's attribute writer would disable frame batching in Terminal.Gui 2.6.0. Recorded bytes alone cannot show how many cells the renderer touched. `MainWindowTests` checks the dirty cells before filtering and compares each frame with a full redraw.

## Windows measurements, 23 December 2026

PowerShell 7.6.11, WezTerm 20261213-151505-e404ea20, .NET SDK 10.0.405, Release with default JIT settings, ANSI driver. Two runs per program in one window, cycling through the three builds in table order. Times in ms are median / p95 / max across both runs unless specified.

| Metric | Twyx 2e7e895 | Updated Twyx | Yazi 26.5.6 |
| --- | ---: | ---: | ---: |
| Single step | 53.87 / 79.08 / 80.38 | 3.15 / 10.25 / 10.65 | 2.62 / 3.55 / 8.08 |
| Repeat response | 51.07 / 77.31 / 94.86 | 3.00 / 3.35 / 15.75 | 2.51 / 13.04 / 16.78 |
| Interval | 46.86 / 48.42 / 95.94 | 33.33 / 33.82 / 46.11 | 33.29 / 43.83 / 47.71 |
| First press, both runs | 57.43 / 78.57 | 12.03 / 12.70 | 2.87 / 3.04 |
| Initial gap, both runs | 233.56 / 233.94 | 250.62 / 250.31 | 250.26 / 250.13 |
| Last response, both runs | 48.62 / 76.61 | 3.11 / 2.96 | 8.37 / 2.30 |
| Visible repeats out of 120, both runs | 85 / 83 | 120 / 120 | 120 / 120 |
| Median bytes per frame, moving / scrolling | 31,432 / 31,432 | 386 / 684 | 415 / 703 |
| CPU %, startup idle / repeats / settled idle | 7.81 / 22.12 / 0.00 | 8.34 / 13.73 / 0.00 | 0.00 / 6.48 / 0.00 |

All six runs ended on `entry-146.txt`. The original build skipped 72 intermediate positions. The other two programs showed every step without duplicates. With the new input loop and original output, two separate runs gave a single-step median of 4.29 ms, repeat median of 4.15 ms and all 240 repeats. Filtering unchanged cells reduced the median bytes per step by 98.8% inside the viewport and 97.8% while scrolling.

Both updated runs had their longest interval on command 31, with input gaps of 33.2 and 33.5 ms. Scrolling started on command 67 with frame intervals of 33.45 and 33.53 ms. The first three presses were consistently slower than subsequent single steps. Startup idle CPU increased by 0.52 percentage points, less than one 15.625 ms accounting increment over 1.5 s. A zero reading after settling means no measurable increment during the sample.

In two separate diagnostic runs with tiered compilation disabled for the child process, the maximum interval fell to 34.83 ms. The median repeat response rose to 4.42 ms. This suggests JIT activity contributes to the spikes. Twyx keeps the runtime defaults.

A separate instrumented pair measured median time to KeyDown and from KeyDown to recorded output. For single presses these changed from 43.42 / 4.27 ms to 0.19 / 5.42 ms with the input changes alone. For repeats they changed from 43.67 / 4.86 ms to 0.14 / 5.06 ms. The input-only profile had one 77.74 ms outlier after KeyDown. It did not recur in the two uninstrumented input-only runs.

An automated reversal test sent 85 Down and 80 Up presses at 30 Hz. Both programs displayed all 165 steps and stopped at entry 006. Hardware repeat, live Windows layout switching and physical display latency still need a manual check.
