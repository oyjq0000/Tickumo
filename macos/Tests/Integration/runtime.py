"""Sample an isolated GUI process with its own app ID, agenda and preferences."""
import argparse
import datetime
import json
import os
from pathlib import Path
import plistlib
import subprocess
import tempfile
import time
import uuid


def run(*args):
    return subprocess.check_output(args, text=True).strip()


parser = argparse.ArgumentParser()
parser.add_argument("bundle", type=Path)
parser.add_argument("--seconds", type=int, default=300)
parser.add_argument("--arch", choices=("arm64", "x86_64"))
args = parser.parse_args()
if args.seconds < 60:
    parser.error("Allow at least a minute for the timer and file monitor.")
with tempfile.TemporaryDirectory(prefix="TickumoSmoke-") as folder:
    root = Path(folder)
    app = root / "Tickumo.app"
    data = root / "data"
    data.mkdir()
    run("ditto", args.bundle, app)
    executable = app / "Contents/MacOS/Tickumo"
    if args.arch:
        # The running test copy has exactly one slice, so it cannot fall back to native.
        thin = root / "thin"
        run("lipo", executable, "-thin", args.arch, "-output", thin)
        thin.replace(executable)
        if run("lipo", "-archs", executable) != args.arch:
            raise RuntimeError("Unexpected architecture")
        print(f"Testing {args.arch} on {os.uname().machine}", flush=True)
    plist = app / "Contents/Info.plist"
    domain = "io.github.oyjq0000.TickumoSmoke." + uuid.uuid4().hex
    run("plutil", "-replace", "CFBundleIdentifier", "-string", domain, plist)
    run("codesign", "--force", "--sign", "-", "--timestamp=none", app)
    run("codesign", "--verify", "--deep", "--strict", app)
    prefs = root / "seed.plist"
    prefs.write_bytes(plistlib.dumps({"welcome.seen": True, "autoHolidays": False,
                                      "macUpdates.v1": json.dumps({"automatic": False}).encode()}))
    samples = []
    initial = datetime.date.today().isoformat()
    agenda = data / "agenda.txt"
    fixture = "".join(f"每天 {initial}|{i // 60:02}:{i % 60:02} 项目{i}\n" for i in range(500))
    agenda.write_text(fixture, encoding="utf8")
    try:
        run("defaults", "import", domain, prefs)
        with (root / "app.log").open("w") as log:
            proc = subprocess.Popen([executable], stdout=log, stderr=log,
                                    env=dict(os.environ, CHINA_CLOCK_DATA_DIR=str(data)))
            try:
                start = time.monotonic()
                while True:
                    elapsed = int(time.monotonic() - start)
                    if proc.poll() is not None:
                        raise RuntimeError(f"Unexpected exit {proc.returncode} after {elapsed}s")
                    fields = run("ps", "-p", str(proc.pid), "-o", "rss=,%cpu=,state=").split()
                    if len(fields) != 3 or fields[2][0] in "TZ":
                        raise RuntimeError(f"Unexpected process state {fields}")
                    rss, cpu = int(fields[0]), float(fields[1])
                    print(f"{elapsed:4}s  RSS {rss:7} KiB  CPU {cpu:5.1f}%  {fields[2]}", flush=True)
                    if elapsed >= 10:
                        samples.append((rss, cpu))
                    if elapsed >= args.seconds:
                        break
                    # Exercise external changes and a transient invalid file without replacing user data.
                    if elapsed < args.seconds - 15:
                        replacement = root / "next.txt"
                        replacement.write_bytes(b"\xff" if len(samples) % 6 == 2 else
                                                (fixture + f"{initial}|08:00 第{elapsed}次\n").encode())
                        replacement.replace(agenda)
                    else:
                        agenda.write_text(fixture, encoding="utf8")
                    time.sleep(min(10, args.seconds - elapsed))
            finally:
                if proc.poll() is None:
                    proc.terminate()
                    try:
                        proc.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        proc.kill()
                        proc.wait()
    finally:
        subprocess.run(["defaults", "delete", domain], check=False)
    rss, cpu = zip(*samples)
    if (data / "calendar-links.v1").exists() or (data / "holidays").exists():
        raise RuntimeError("Unexpected account or network cache in offline launch")
    if agenda.read_text(encoding="utf8") != fixture:
        raise RuntimeError("Unexpected writes to test agenda")
    print(f"PASS — isolated app {elapsed}s, 500 recurring rows, warm RSS {min(rss)}–{max(rss)} KiB, "
          f"last {rss[-1]} KiB, sample mean CPU {sum(cpu)/len(cpu):.2f}%")
