"""Exercise the packaged Mach-O executable with a private agenda and no running UI."""
from datetime import date, timedelta
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def exercise(command, folder, readonly):
    args = [str(command), "--mcp"] + (["--read-only"] if readonly else [])
    messages = []

    def request(method, **params):
        messages.append(dict(jsonrpc="2.0", id=len(messages), method=method, params=params))

    def call(name, **arguments):
        request("tools/call", name="agenda_" + name, arguments=arguments)

    request("initialize", protocolVersion="2025-06-18", capabilities={})
    messages.append(dict(jsonrpc="2.0", method="notifications/initialized"))
    request("tools/list")
    call("add", date="2027-02-06", text="春节", recurrence="lunar_yearly", dry_run=True)
    call("add", date="2027-02-06", text="拜年", time="08:05")
    call("search", query="拜年")
    call("list", **{"from": "2027-02-06", "to": "2027-02-06"})
    call("next")
    ref = "2027-02-06|08:05 拜年"
    call("update", ref=ref, time="12:30")
    call("delete", ref=ref)
    call("delete", query="拜")
    call("update", query="拜", text="会面", dry_run=True)
    call("delete", query="拜年")
    call("list", start="2027-02-06")
    request("ping")
    payload = b"".join((json.dumps(m, ensure_ascii=False) + "\n").encode() for m in messages)
    data = Path(folder) / "agenda.txt"
    original = "# 测试\n每周 2027-02-06|09:00 本地周会\n"
    data.write_text(original, encoding="utf-8")
    proc = subprocess.run(args, input=payload, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                          env=dict(os.environ, CHINA_CLOCK_DATA_DIR=folder), check=True, timeout=20)
    replies = [json.loads(line) for line in proc.stdout.splitlines()]
    assert [row["id"] for row in replies] == [m["id"] for m in messages if "id" in m]
    results = {row["id"]: row["result"] for row in replies}
    assert results[0]["protocolVersion"] == "2025-06-18" and results[14] == {}
    assert len(results[2]["tools"]) == (3 if readonly else 6)
    assert results[9]["isError"] and results[10]["isError"]
    assert results[13]["isError"] and "from" in results[13]["content"][0]["text"]
    if not readonly:
        assert "ref=2027-02-06|12:30 拜年" in results[10]["content"][0]["text"]
        assert "原日程 2027-02-06|12:30 拜年" in results[11]["content"][0]["text"]
    for idx in (3, 4, 8, 11, 12):
        assert results[idx]["isError"] == readonly
    for idx in (5, 6, 7):
        assert not results[idx]["isError"]
    if not readonly:
        assert "农历 01-01|春节" in results[3]["content"][0]["text"]
        assert all(ref in results[idx]["content"][0]["text"] for idx in (5, 6))
        assert "12:30 拜年" in data.with_suffix(".txt.bak").read_text(encoding="utf-8")
    assert data.read_text(encoding="utf-8") == original
    assert not (Path(folder) / "calendar-links.v1").exists()


def check_next(command):
    day = date.today()
    soon, later = day + timedelta(days=5), day + timedelta(days=6)
    cases = [
        ([f"倒数 {soon}|出发", f"{later}|09:00 客户会议"], "客户会议"),
        ([f"{soon}|09:00 客户会议", f"{soon}|全天记录"], "客户会议"),
        ([f"{soon}|09:00 B", f"{soon}|09:00 A"], "09:00 B"),
        ([f"{day - timedelta(days=5)} {soon}|展览", f"{later}|09:00 客户会议"], "展览"),
    ]
    message = dict(jsonrpc="2.0", id=1, method="tools/call", params=dict(name="agenda_next", arguments={}))
    with tempfile.TemporaryDirectory() as folder:
        data = Path(folder) / "agenda.txt"
        for rows, wanted in cases:
            original = "\n".join(rows) + "\n"
            data.write_text(original, encoding="utf-8")
            reply = subprocess.run([str(command), "--mcp", "--read-only"], input=json.dumps(message) + "\n",
                                   text=True, capture_output=True, timeout=20, check=True,
                                   env=dict(os.environ, CHINA_CLOCK_DATA_DIR=folder))
            result = json.loads(reply.stdout)["result"]
            assert not result["isError"] and wanted in result["content"][0]["text"]
            assert data.read_text(encoding="utf-8") == original
    print("PASS — MCP next: countdown, all-day, stable order and multi-day")


def check_candidates(command):
    rows = ["每年 03-28|生日", "农历 01-01|生日", "2027-02-01|09:30 周会", "2027-02-02|09:30 周会"]
    calls = [
        ("search", {"query": "生日"}),
        ("delete", {"query": "周会"}),
        ("add", {"date": "2027-02-01", "time": "9:30", "text": "周会"}),
        ("add", {"date": "2027-02-01", "time": "9:30", "text": "面谈", "dry_run": True}),
        ("add", {"date": "2027-02-01", "time": "9:3", "text": "无效"}),
    ]
    payload = "".join(json.dumps(dict(jsonrpc="2.0", id=i, method="tools/call",
        params=dict(name="agenda_" + tool, arguments=args))) + "\n" for i, (tool, args) in enumerate(calls))
    with tempfile.TemporaryDirectory() as folder:
        data = Path(folder) / "agenda.txt"
        original = "\n".join(rows) + "\n"
        data.write_text(original, encoding="utf-8")
        proc = subprocess.run([str(command), "--mcp"], input=payload, capture_output=True, text=True,
                              env=dict(os.environ, CHINA_CLOCK_DATA_DIR=folder), check=True, timeout=20)
        results = [json.loads(line)["result"] for line in proc.stdout.splitlines()]
        assert [r["isError"] for r in results] == [False, True, True, False, True]
        texts = [r["content"][0]["text"] for r in results]
        assert texts[0].count("下次公历") == 2
        assert all("ref=" + row in texts[1] for row in rows[2:])
        assert "ref=" + rows[2] in texts[2] and "09:30 面谈" in texts[3]
        assert data.read_text(encoding="utf-8") == original
    print("PASS — MCP anniversary dates, candidate refs, hour formats and no unintended writes")


if __name__ == "__main__":
    executable = Path(sys.argv[1]).resolve()
    check_next(executable)
    check_candidates(executable)
    for mode in (False, True):
        with tempfile.TemporaryDirectory() as isolated:
            exercise(executable, isolated, mode)
    print("PASS — MCP stdio: handshake, six tools, stale reference, read-only and backup")
