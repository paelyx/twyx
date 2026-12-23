"""Parse the controlled 293 x 69 fixture. Fail closed on unknown output formats."""
from collections import defaultdict
import json
from pathlib import Path
import re
import statistics
import sys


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


def frames(path, keys, markers):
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
    pos = 1
    for stamp, chunk in chunks:
        pending += chunk
        while delimiter in pending:
            body, _, pending = pending.partition(delimiter)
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
                match = re.findall(r"244;227;161m( entry-)?(\d+)", body)
                require(len(match) == 1, f"Unknown Twyx update {body[:100]!r}")
                prefix, digits = match[0]
                if not prefix:
                    # The last row stays selected while the list scrolls.
                    require(f"\033[68;{12-len(digits)}H" in body, "Unexpected partial selection")
                pos = int(digits if prefix else str(pos)[:-len(digits)] + digits)
                scroll = pos > header["height"] - 2
            when = a + (stamp - t0) * (b - a) / (t1 - t0)
            yield pos - 1, when, len((body + delimiter).encode()), scroll
    require(re.fullmatch(r"(?:\033\[\d+;\d+H)*", pending), "Incomplete frame")
    require(pos == len(keys) + 1 == 146, f"Wrong final entry {pos}")


def examine(path):
    data = json.loads(path.with_suffix(".json").read_text())
    keys = data["keys"]
    require(data["exit"] == 0 and len(keys) == 145, "Bad exit or incomplete input")
    updates = list(frames(path, keys, data["markers"]))
    steps = diff([0] + [i for i, *rest in updates])
    repeats = [(i, t) for i, t, *_ in updates if i > 25]
    print(path.stem, "repeats", len(repeats), "duplicates", steps.count(0),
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
    path.with_suffix(".results.json").write_text(json.dumps(
        dict(updates=updates, latency=latency, metrics={k: stats(v) for k, v in out.items()})))
    return out


if __name__ == "__main__":
    for directory in sys.argv[1:]:
        totals = defaultdict(lambda: defaultdict(list))
        versions = json.loads((Path(directory) / "versions.json").read_text())
        paths = sorted(Path(directory).glob("*.cast"))
        if "runs" in versions:
            expected = [f"{app}-{i+1}" for i, app in enumerate(versions["runs"])]
            require(sorted(expected) == [p.stem for p in paths], "Incomplete series")
        for path in paths:
            for k, values in examine(path).items():
                totals[path.stem.split("-")[0]][k].extend(values)
        require(totals, "No recordings")
        for app, series in totals.items():
            print(directory, app, {k: stats(v) for k, v in series.items()})
