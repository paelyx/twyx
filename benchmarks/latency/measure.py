"""Run from PowerShell on Windows with WezTerm and Yazi on PATH."""
import argparse
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess as sp
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[2]
HOST = ROOT / "src/Paelyx.Twyx.Host/bin/Release/net10.0/Paelyx.Twyx.Host.exe"
DEFAULT_SETTINGS = ROOT / "src/Paelyx.Twyx.Host/settings.json"


def supports_settings(exe):
    host_dll = Path(exe).with_name("Paelyx.Twyx.Host.dll")
    return host_dll.exists() and b"Paelyx.Twyx.Host.settings.json" in host_dll.read_bytes()


def uses_ctrl_quit(exe):
    terminal_dll = Path(exe).with_name("Paelyx.Twyx.Terminal.dll")
    if not terminal_dll.exists():
        return False
    data = terminal_dll.read_bytes()
    return b"IsQuitGesture" in data or b"KeyActionCatalog" in data


def supports_drive_bar(exe):
    terminal_dll = Path(exe).with_name("Paelyx.Twyx.Terminal.dll")
    return terminal_dll.exists() and b"DriveBarRenderer" in terminal_dll.read_bytes()


def resolve_quit_key(mode, exe):
    if mode == "ctrl+q":
        return True
    if mode == "q":
        return False
    return uses_ctrl_quit(exe)


def mixed_fixture(data):
    extensions = "cs json ps1 zip png txt csproj yml exe 7z mp4 sln yaml bat rar jpg slnx cmd mp3".split() + [""]
    directories, files = [], []
    for i in range(1, 31):
        name = ("." if i % 5 == 0 else "") + f"dir-{i:03}" + (".zip" if i % 5 == 1 else "")
        (data / name).mkdir()
        directories.append(name + "\\")
    for i in range(1, 291):
        ext = extensions[(i - 1) % len(extensions)]
        name = ("." if i % 11 == 0 else "") + f"item-{i:03}" + (f".{ext}" if ext else "")
        path = data / name
        path.write_bytes(bytes(i * 37))
        if i % 7 == 0:
            if not kernel.SetFileAttributesW(str(path), 2):  # FILE_ATTRIBUTE_HIDDEN
                raise c.WinError(c.get_last_error())
        files.append(name)
    return sorted(directories) + sorted(files)


def series(baseline, quit_key="auto", baseline_quit_key="auto", mixed=False):
    folder = ROOT / "artifacts/measurements" / uuid.uuid4().hex[:12]
    folder.mkdir(parents=True)
    # Keep test fixtures out of the repository and Yazi's parent-directory pane.
    with tempfile.TemporaryDirectory(prefix=f"twyx-bench-{folder.name}-") as tmp:
        tmp_root = Path(tmp)
        data = tmp_root / "fixture" / "data"
        data.mkdir(parents=True)
        if mixed:
            names = mixed_fixture(data)
        else:
            for i in range(1, 321):
                (data / f"entry-{i:03}.txt").touch()
        print(folder, flush=True)
        apps = {}
        if baseline:
            apps["baseline"] = str(baseline.resolve(strict=True))
        apps["twyx"] = str(HOST.resolve(strict=True))
        if not mixed:
            apps["yazi"] = shutil.which("yazi")
        versions = {exe: sp.check_output([exe, "--version"], text=True).strip()
                    for exe in ("wezterm", "yazi", "dotnet", "pwsh") if exe != "yazi" or not mixed}
        if mixed:
            versions["mixed_names"] = names
            rounded = not os.environ.get("TWYX_CURSOR_STYLE") and not os.environ.get("WT_SESSION")
            versions["expected_drive_masks"] = {"twyx": rounded}
            if baseline:
                # Before HighlightFrame, only the file row could have masks on Tab.
                terminal = baseline.with_name("Paelyx.Twyx.Terminal.dll")
                versions["expected_drive_masks"]["baseline"] = rounded and b"HighlightFrame" in terminal.read_bytes()
        versions["commit"] = sp.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
        versions["terminal_sha256"] = {
            app: hashlib.sha256(Path(exe).with_name("Paelyx.Twyx.Terminal.dll").read_bytes()).hexdigest()
            for app, exe in apps.items() if app != "yazi"}
        versions["expected_list_rows"] = {
            app: (64 if supports_drive_bar(exe) else 66) if supports_settings(exe) else 67
            for app, exe in apps.items() if app != "yazi"}
        versions["supports_settings"] = {
            app: supports_settings(exe)
            for app, exe in apps.items() if app != "yazi"}
        versions["quit_with_ctrl"] = {
            app: False if app == "yazi"
            else resolve_quit_key(baseline_quit_key if app == "baseline" else quit_key, exe)
            for app, exe in apps.items()}
        versions["quit_key"] = {
            app: "ctrl+q" if ctrl else "q"
            for app, ctrl in versions["quit_with_ctrl"].items()}
        versions["runs"] = list(apps) * 2
        versions["apps"] = apps
        versions["data_dir"] = str(data)
        versions["config_root"] = str(tmp_root / "config")
        (folder / "versions.json").write_text(json.dumps(versions, indent=2))
        sp.run(["wezterm", "--config", "initial_cols=293", "--config", "initial_rows=69",
                "start", "--always-new-process", "--", sys.executable, __file__,
                "--record", str(folder)], check=True)
    sp.run([sys.executable, Path(__file__).with_name("report.py"), folder], check=True)


def record(folder):
    versions = json.loads((folder / "versions.json").read_text())
    data_dir = Path(versions.get("data_dir", folder / "fixture/data"))
    config_root = Path(versions.get("config_root", folder / "config"))
    for i, app in enumerate(versions["runs"]):
        prefix = folder / f"{app}-{i+1}"
        ctrl_quit = versions.get("quit_with_ctrl", {}).get(app, False)
        cmd = ["wezterm", "record", "-o", str(prefix.with_suffix(".cast")),
               "--cwd", str(data_dir), "--", sys.executable, __file__,
               "--feed", str(prefix), versions["apps"][app]]
        if app != "yazi":
            config_dir = config_root / f"{app}-{i+1}"
            config_dir.mkdir(parents=True, exist_ok=True)
            if versions.get("supports_settings", {}).get(app):
                if app == "twyx" and ctrl_quit and DEFAULT_SETTINGS.exists():
                    shutil.copyfile(DEFAULT_SETTINGS, config_dir / "settings.json")
                else:
                    # Keep older baselines warning-free using their own embedded defaults.
                    (config_dir / "settings.json").write_text(
                        json.dumps({"schemaVersion": 1, "ui": {"showKeyHints": True}}, indent=2) + "\n",
                        encoding="utf8")
            cmd.append(str(config_dir))
        if ctrl_quit:
            cmd.append("--ctrl-quit")
        if "mixed_names" in versions:
            cmd.append("--mixed")
        sp.run(cmd, check=True)
        if not prefix.with_suffix(".json").exists():
            raise RuntimeError(f"No data for {prefix}")


kernel = c.WinDLL("kernel32", use_last_error=True)
kernel.GetStdHandle.restype = c.c_void_p


def key(vk=40, scan=80, char=0, flags=256):
    handle = c.c_void_p(kernel.GetStdHandle(-10))
    data = b"".join(struct.pack("<HHIHHHHI", 1, 0, down, 1, vk, scan, char, flags)
                    for down in (1, 0))
    n = c.c_ulong()
    stamp = time.perf_counter()
    if not kernel.WriteConsoleInputW(handle, data, 2, c.byref(n)) or n.value != 2:
        raise c.WinError(c.get_last_error())
    return stamp


def cpu(process):
    times = (c.c_uint64 * 4)()
    if not kernel.GetProcessTimes(c.c_void_p(int(process._handle)),
                                  *(c.byref(times, i * 8) for i in range(4))):
        raise c.WinError(c.get_last_error())
    return time.perf_counter(), (times[2] + times[3]) / 10_000_000


def marker(name):
    print(f"\033]2;BENCH{name}\007", end="", flush=True)
    return time.perf_counter()


def until(stamp):
    time.sleep(max(0, stamp - time.perf_counter()))


def mixed_keys(start):
    keys = []
    for count, interval, args in [(40, 1/30, ()), (20, .1, (9, 15, 9, 0)), (105, 1/30, ())]:
        for i in range(count):
            until(start + i * interval)
            keys.append(key(*args))
        start = keys[-1] + .2
    return keys


def feed(prefix, exe, config_dir=None, ctrl_quit=False, mixed=False):
    env = os.environ.copy()
    if config_dir is not None:
        env["TWYX_CONFIG_DIR"] = str(Path(config_dir).resolve())
    start = time.perf_counter()
    p = sp.Popen([exe], env=env)
    try:
        until(start + 1.0)
        if p.poll() is not None:
            raise RuntimeError(f"{exe} exited during startup ({p.returncode})")
        idle = [cpu(p)]
        until(start + 2.5)
        idle.append(cpu(p))
        a = marker(0)
        if mixed:
            busy = [cpu(p)]
            keys = mixed_keys(a + .15)
        else:
            keys = []
            for i in range(24):
                until(a + .12 + i * .163)
                keys.append(key())
            until(a + .12 + 4.2)
            keys.append(key())
            until(keys[-1] + .24)
            busy = [cpu(p)]
            for i in range(120):
                until(keys[24] + .25 + i / 30)
                keys.append(key())
        until(keys[-1] + .12)
        busy.append(cpu(p))
        until(keys[-1] + .4)
        b = marker(1)
        time.sleep(.5)
        steady = [cpu(p)]
        time.sleep(4)
        steady.append(cpu(p))
        if ctrl_quit:
            key(81, 16, 17, 8)  # Ctrl+Q (LEFT_CTRL_PRESSED)
        else:
            key(81, 16, 113, 0)  # Q
        p.wait(timeout=4)
    finally:
        if p.poll() is None:
            p.kill()
            p.wait()
    payload = dict(
        exe=exe, keys=keys, markers=[a, b], idle=idle, steady=steady, busy=busy, exit=p.returncode)
    if config_dir is not None:
        payload["config_dir"] = str(Path(config_dir).resolve())
    prefix.with_suffix(".json").write_text(json.dumps(payload, indent=2))


if __name__ == "__main__":
    if sys.argv[1:2] == ["--feed"]:
        feed_args = sys.argv[2:]
        ctrl_quit = "--ctrl-quit" in feed_args
        positional = [a for a in feed_args if a not in ("--ctrl-quit", "--mixed")]
        feed(Path(positional[0]), positional[1], positional[2] if len(positional) > 2 else None, ctrl_quit, "--mixed" in feed_args)
    elif sys.argv[1:2] == ["--record"]:
        record(Path(sys.argv[2]))
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--baseline", type=Path, help="Path to a second Twyx executable")
        parser.add_argument("--quit-key", choices=("auto", "q", "ctrl+q"), default="auto",
                            help="Quit shortcut for candidate Twyx build (default: auto)")
        parser.add_argument("--baseline-quit-key", choices=("auto", "q", "ctrl+q"), default="auto",
                            help="Quit shortcut for baseline Twyx build (default: auto)")
        parser.add_argument("--mixed", action="store_true", help="Measure Twyx movement, Tab and scrolling on mixed entries")
        args = parser.parse_args()
        series(args.baseline, args.quit_key, args.baseline_quit_key, args.mixed)
