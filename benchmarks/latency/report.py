"""Parse the controlled 293 x 69 fixture. Fail closed on unknown output formats."""
from collections import defaultdict
import base64
import json
from pathlib import Path
import re
import statistics
import sys


def edge_mask(side):
    assets = Path(__file__).resolve().parents[2] / "src/Paelyx.Twyx.Terminal/Rendering"
    png = base64.b64encode((assets / f"Edge{side}.png").read_bytes()).decode("ascii")
    return f"\033]1337;File=inline=1;width=1;height=1;preserveAspectRatio=0:{png}\007"


LEFT_MASK, RIGHT_MASK = edge_mask("Left"), edge_mask("Right")
ROUNDED_DRIVE = re.compile(r"\033\[1;(\d+)H(?:\033\[[0-9;]*m)+ [A-Z]: ")
TAB_FRAMES = range(40, 60)


def check_edges(body, row, left, expected):
    # Only the exact pair on the selected row may follow the text frame.
    # The recorded size and end timestamp still include both images.
    suffix = f"\0337\033[{row};{left}H{LEFT_MASK}\033[{row};{left+144}H{RIGHT_MASK}\0338"
    if expected:
        require(body.endswith(suffix), f"Missing or misplaced masks at {row},{left}")
        body = body[:-len(suffix)]
    require("\033]1337;" not in body and "\0337" not in body and "\0338" not in body,
            "Unexpected cursor image or saved cursor")
    return body


def require(test, message):
    if not test:
        raise ValueError(message)


def stats(values):
    samples = sorted(values)
    return [round(x, 3) for x in (statistics.median(samples),
            samples[round((len(samples)-1) * .95)], samples[-1])] if samples else []


def diff(items):
    return [b - a for a, b in zip(items, items[1:])]


def cpu(samples):
    (start, a), (end, b) = samples
    return 100 * (b - a) / (end - start)


def detect_twyx_layout(preamble, height):
    # Terminal.Gui draws the top border starting with '┌' and bottom border starting with '└' at column 1.
    top_matches = re.findall(r"\033\[(\d+);1H(?:\033\[[;0-9]*m)*┌", preamble)
    require(top_matches, "Could not detect Twyx top frame row in initial render")
    top_border_row = int(top_matches[-1])
    require(top_border_row in (1, 2),
            f"Unexpected Twyx top border row {top_border_row}")

    bottom_matches = re.findall(r"\033\[(\d+);1H(?:\033\[[;0-9]*m)*└", preamble)
    require(bottom_matches, "Could not detect Twyx bottom frame row in initial render")
    bottom_border_row = int(bottom_matches[-1])

    first_content_row = top_border_row + 1
    has_parent = bool(re.search(
        rf"\033\[{first_content_row};[23]H(?:\033\[[;0-9]*m)* ?\[\.\.\]",
        preamble))
    first_entry_row = first_content_row + (1 if has_parent else 0)
    last_entry_row = bottom_border_row - 1
    list_rows = last_entry_row - first_entry_row + 1
    require(list_rows in (height - 2, height - 3, height - 4, height - 5),
            f"Unexpected Twyx list height {list_rows} (top={top_border_row}, bottom={bottom_border_row}, parent={has_parent}, height={height})")
    return first_entry_row, last_entry_row, list_rows


def recorded_frames(path, markers, expected_list_rows):
    yazi = path.name.startswith("yazi")
    with path.open(encoding="utf8") as file:
        header = json.loads(next(file))
        require((header["width"], header["height"]) == (293, 69), "Unexpected terminal size")
        output = [(t, s) for t, kind, s in map(json.loads, file) if kind == "o"]
    stream = "".join(s for _, s in output)
    bounds = []
    for i in range(2):
        tag = f"\033]2;BENCH{i}\007"
        require(stream.count(tag) == 1, f"Missing or duplicate marker {i}")
        bounds.append((stream.index(tag), len(tag)))
    (start, length), (end, _) = bounds
    preamble = stream[:start]
    list_rows = first_entry_row = last_entry_row = None
    if not yazi:
        first_entry_row, last_entry_row, list_rows = detect_twyx_layout(preamble, header["height"])
        if expected_list_rows is not None:
            require(list_rows == expected_list_rows,
                    f"Twyx list height {list_rows} does not match expected {expected_list_rows}")
    start += length
    offset = 0
    chunks = []
    for stamp, text in output:
        stop = offset + len(text)
        if offset < start <= stop:
            t0 = stamp
        if offset <= end < stop:
            t1 = stamp
        if stop > start and offset < end:
            chunks.append((stamp, text[max(0, start-offset):end-offset]))
        offset = stop
    a, b = markers
    require(abs((t1 - t0) - (b - a)) < .005, "Clock sync drift > 5 ms")
    delimiter = "\033[?2026l" if yazi else "\033[?25l"
    pending = ""
    recorded = []
    for stamp, chunk in chunks:
        pending += chunk
        while delimiter in pending:
            body, _, pending = pending.partition(delimiter)
            when = a + (stamp - t0) * (b - a) / (t1 - t0)
            recorded.append((when, body, len((body + delimiter).encode())))
    require(re.fullmatch(r"(?:\033\[\d+;\d+H)*", pending), "Incomplete frame")
    return recorded, list_rows, first_entry_row, last_entry_row


def frames(path, keys, markers, expected_list_rows=None):
    recorded, list_rows, first_entry_row, last_entry_row = recorded_frames(path, markers, expected_list_rows)
    yazi = path.name.startswith("yazi")
    masked = any(LEFT_MASK in body for _, body, _ in recorded)
    pos = 1
    updates = []
    for when, body, size in recorded:
        if yazi:
            # The status counter is right-aligned. Yazi only writes changed digits.
            match = re.findall(r"\033\[69;1[789]H(?:\033\[[;0-9]*m)*(\d+)", body)
            if not match:
                # Ignore only updates outside the listing (parent, preview,
                # job indicator) and empty synchronization frames.
                moves = re.findall(r"\033\[(\d+);(\d+)H", body)
                require(body.startswith("\033[?2026h") and "entry-" not in body
                        and all(int(x) < 39 or int(x) >= 184 for y, x in moves)
                        and (moves or re.fullmatch(r"\033\[\?2026h(?:\033\[\d*m)*\033\[\?25l", body)),
                        f"Unknown Yazi update {body[:180]!r}")
                continue
            require(len(match) == 1 and "\033[7m" in body, "Ambiguous Yazi movement")
            digits, = match
            pos = int(str(pos)[:-len(digits)] + digits)
            names = re.findall(r"\033\[7m[^\033]*entry-(\d+)", body)
            require(not names or list(map(int, names)) == [pos], "Counter disagrees with selection")
            scroll = bool(re.search(r"\033\[2;(?:48|49|50)H", body))
        else:
            # Restrict cursor search to the name column in the file list so drive-bar
            # highlights (same color) and metadata digits (size/date) are ignored.
            row = col = None
            bg = None
            match = []
            for part in re.split(r"(\033\[[0-9;]*[Hm])", body.partition("\0337")[0]):
                if not part:
                    continue
                if part.startswith("\033[") and part.endswith("H"):
                    row, col = map(int, part[2:-1].split(";"))
                elif part.startswith("\033[38;2;"):
                    continue
                elif part.startswith("\033[48;2;"):
                    bg = part[7:-1]
                elif part.endswith("m") and part.startswith("\033["):
                    bg = None
                else:
                    if bg == "244;227;161" and row is not None and col is not None and first_entry_row <= row <= last_entry_row:
                        if col == 2:
                            found = re.match(r"( entry-)(\d+)", part)
                            if found:
                                match.append((row, col, found.group(1), found.group(2)))
                        elif row == last_entry_row and 9 <= col <= 11:
                            found = re.match(r"(\d+)", part)
                            if found:
                                match.append((row, col, "", found.group(1)))
                    if col is not None:
                        col += len(part)
            require(len(match) == 1, f"Unknown Twyx update {body[:100]!r}")
            matched_row, matched_col, prefix, digits = match[0]
            check_edges(body, matched_row, 2, masked and bool(prefix))
            if not prefix:
                # The last row stays selected while the list scrolls.
                require(matched_row == last_entry_row and matched_col == 12 - len(digits),
                        f"Unexpected partial selection (expected row {last_entry_row} col {12-len(digits)}, got row {matched_row} col {matched_col})")
            pos = int(digits if prefix else str(pos)[:-len(digits)] + digits)
            scroll = pos > list_rows
        updates.append((pos - 1, when, size, scroll))
    require(pos == len(keys) + 1 == 146, f"Wrong final entry {pos}")
    return updates, list_rows


def mixed_cells(body):
    # The mixed fixture uses ASCII. Track the active RGB pair across partial writes.
    row = col = fg = bg = None
    for part in re.split(r"(\033\[[0-9;]*[Hm])", body):
        if not part:
            continue
        if part.startswith("\033[") and part.endswith("H"):
            row, col = map(int, part[2:-1].split(";"))
        elif part.startswith("\033[38;2;"):
            fg = part[7:-1]
        elif part.startswith("\033[48;2;"):
            bg = part[7:-1]
        else:
            require(part.isascii() and part.isprintable() and all((row, col, fg, bg)),
                    f"Unexpected mixed output {part[:80]!r}")
            for char in part:
                yield row, col, fg, bg, char
                col += 1


def check_drive_masks(body, expected):
    # Tab recolors both drive slots. The older build keeps square brackets.
    # Accept only two exact masks at the matching four-cell slots.
    slots = ROUNDED_DRIVE.findall(body)
    if not expected:
        require(not slots, "Unexpected rounded drives")
        return body, []
    require(len(slots) == 2, "Expected two rounded drives")
    suffix = ""
    columns = list(map(int, slots))
    for col, offset in zip(columns, (0, 146)):
        require(3 <= col - offset <= 144 and (col - offset - 3) % 5 == 0,
                f"Unexpected drive column {col}")
        suffix += f"\0337\033[1;{col}H{LEFT_MASK}\033[1;{col+3}H{RIGHT_MASK}\0338"
    require(body.endswith(suffix), "Missing or misplaced drive masks")
    return body[:-len(suffix)], columns


def examine_mixed(path, expected_rows, names, reference, expected_drive_masks=None):
    data = json.loads(path.with_suffix(".json").read_text())
    recorded, rows, first_entry_row, last_entry_row = recorded_frames(path, data["markers"], expected_rows)
    require(data["exit"] == 0 and len(recorded) == len(data["keys"]) == 165, "Incomplete mixed run")
    metrics = defaultdict(list)
    selected = {}
    masked = any(LEFT_MASK in body for _, body, _ in recorded)
    if expected_drive_masks is None:
        # Legacy casts have no declared drive style. Infer it once for all Tab frames.
        expected_drive_masks = any(ROUNDED_DRIVE.search(recorded[i][1]) for i in TAB_FRAMES)
    left_index = 0
    right = False
    for i, ((when, body, size), key) in enumerate(zip(recorded, data["keys"])):
        tab = i in TAB_FRAMES
        if tab:
            right = not right
        else:
            left_index += 1
        index = 0 if right else left_index
        row = min(first_entry_row + index, last_entry_row)
        x = 149 if right else 3
        body, drives = check_drive_masks(body, expected_drive_masks) if tab else (body, [])
        body = check_edges(body, row, x-1, masked and index < rows)
        cells = list(mixed_cells(body))
        if drives:
            # Compare the same underlying text, positions and colors after
            # verifying the replacement of the brackets by the masked spaces.
            brackets = {pos: char for start in drives for pos, char in ((start, "["), (start+3, "]"))}
            cells = [(y, col, fg, bg, brackets.get(col, char) if y == 1 else char)
                     for y, col, fg, bg, char in cells]
        if i < len(reference):
            require(cells == reference[i], f"{path.stem} frame {i+1} differs from first run")
        else:
            reference.append(cells)
        cursor = [(y, col, char) for y, col, _, bg, char in cells
                  if bg == "244;227;161" and first_entry_row <= y <= last_entry_row]
        require(cursor and all(y == row and x-1 <= col < x+144 for y, col, _ in cursor),
                f"Wrong cursor at frame {i+1}")
        for y, col, char in cursor:
            selected[y, col] = char
        name = "".join(selected.get((row, col), " ") for col in range(x, x+32)).rstrip()
        require(name == names[index], f"Frame {i+1}: expected {names[index]}, got {name}")
        latency = (when - key) * 1000
        require(latency >= 0, "Output before input")
        group = "tab" if tab else "scroll" if index >= rows else "move"
        metrics[group].append(latency)
        metrics[group + "_bytes"].append(size)
        metrics[group + "_backgrounds"].append(body.count("\033[48;2;24;22;22m") + body.count("\033[48;2;16;19;26m"))
    summary = {k: stats(v) for k, v in metrics.items()}
    result = dict(list_rows=rows, frames=len(recorded), metrics=summary, samples=metrics)
    path.with_suffix(".results.json").write_text(json.dumps(result))
    print(path.stem, "list_rows", rows, "frames", len(recorded), summary)
    return metrics


def examine(path, expected_list_rows=None):
    data = json.loads(path.with_suffix(".json").read_text())
    keys = data["keys"]
    require(data["exit"] == 0 and len(keys) == 145, "Bad exit or incomplete input")
    updates, list_rows = frames(path, keys, data["markers"], expected_list_rows)
    steps = diff([0] + [i for i, *rest in updates])
    repeats = [(i, t) for i, t, *_ in updates if i > 25]
    print(path.stem, "list_rows", list_rows, "repeats", len(repeats), "duplicates", steps.count(0),
          "jumps", sum(d > 1 for d in steps), "missing", sum(max(0, d-1) for d in steps),
          "backwards", sum(d < 0 for d in steps))
    require(all(d >= 0 for d in steps), "Reversed movement")
    require(steps[:25] == [1]*25, "Incomplete single steps")
    # Assign skipped positions the timestamp of the first frame that passed them.
    latency = [(next(t for i, t, *_ in updates if i >= j) - k) * 1000
               for j, k in enumerate(keys, 1)]
    require(min(latency) >= 0, "Output before input")
    out = dict(first=[latency[0]], single=latency[1:25], repeat=latency[25:],
               interval=diff([t*1000 for i, t in repeats]),
               initial_gap=[(repeats[0][1] - updates[24][1])*1000],
               tail=[(updates[-1][1] - keys[-1])*1000],
               bytes=[n for i, t, n, scroll in updates if not scroll],
               scroll_bytes=[n for i, t, n, scroll in updates if scroll],
               idle=[cpu(data["idle"])], busy=[cpu(data["busy"])])
    if "steady" in data:
        out["steady"] = [cpu(data["steady"])]
    if data.get("keydown"):
        down = data["keydown"]
        require(len(down) == len(keys), "Incomplete KeyDown profile")
        before = [(d-k)*1000 for d, k in zip(down, keys)]
        after = [l-d for l, d in zip(latency, before)]
        out.update(before=before[1:25], after=after[1:25],
                   repeat_before=before[25:], repeat_after=after[25:])
    print({k: stats(v) for k, v in out.items()})
    result_payload = dict(updates=updates, latency=latency, metrics={k: stats(v) for k, v in out.items()})
    if list_rows is not None:
        result_payload["list_rows"] = list_rows
    path.with_suffix(".results.json").write_text(json.dumps(result_payload))
    return out


if __name__ == "__main__":
    for directory in sys.argv[1:]:
        totals = defaultdict(lambda: defaultdict(list))
        versions = json.loads((Path(directory) / "versions.json").read_text())
        expected_rows_map = versions.get("expected_list_rows", {})
        paths = sorted(Path(directory).glob("*.cast"))
        if "runs" in versions:
            expected = [f"{app}-{i+1}" for i, app in enumerate(versions["runs"])]
            require(sorted(expected) == [p.stem for p in paths], "Incomplete series")
        reference = []
        for path in paths:
            app = path.stem.split("-")[0]
            rows = expected_rows_map.get(app)
            if "mixed_names" in versions:
                drive_masks = versions.get("expected_drive_masks", {}).get(app)
                metrics = examine_mixed(path, rows, versions["mixed_names"], reference, drive_masks)
            else:
                metrics = examine(path, rows)
            for k, values in metrics.items():
                totals[app][k].extend(values)
        require(totals, "No recordings")
        for app, series in totals.items():
            print(directory, app, {k: stats(v) for k, v in series.items()})
