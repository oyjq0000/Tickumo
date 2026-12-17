"""Losslessly recompress companion PNG strips with Zopfli and RGBA verification.

Build-time only: requires Pillow and zopfli. Dry-run by default; use --apply to
replace only smaller verified files. Originals and reports go under artifacts/.
"""
from __future__ import annotations

import argparse
import binascii
import hashlib
import json
import os
import shutil
import struct
import zlib
from datetime import datetime
from pathlib import Path

from PIL import Image
from zopfli import zlib as zopfli_zlib


def rgba_digest(path: Path) -> tuple[tuple[int, int], str]:
    with Image.open(path) as image:
        rgba = image.convert("RGBA")
        return rgba.size, hashlib.sha256(rgba.tobytes()).hexdigest()


def chunk(kind: bytes, payload: bytes) -> bytes:
    crc = binascii.crc32(payload, binascii.crc32(kind)) & 0xFFFFFFFF
    return struct.pack(">I", len(payload)) + kind + payload + struct.pack(">I", crc)


def recompress_png(source: Path, target: Path) -> None:
    """Preserve PNG filters and non-IDAT chunks; only recompress the IDAT stream."""
    data = source.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise RuntimeError(f"Not a PNG: {source.name}")
    offset = 8
    chunks = []
    compressed = []
    while offset < len(data):
        if offset + 12 > len(data):
            raise RuntimeError(f"Truncated PNG chunk: {source.name}")
        length = struct.unpack(">I", data[offset:offset + 4])[0]
        end = offset + 12 + length
        if end > len(data):
            raise RuntimeError(f"Truncated PNG payload: {source.name}")
        kind = data[offset + 4:offset + 8]
        payload = data[offset + 8:offset + 8 + length]
        expected = struct.unpack(">I", data[offset + 8 + length:end])[0]
        actual = binascii.crc32(payload, binascii.crc32(kind)) & 0xFFFFFFFF
        if expected != actual:
            raise RuntimeError(f"PNG CRC mismatch: {source.name}")
        chunks.append((kind, payload, data[offset:end]))
        if kind == b"IDAT":
            compressed.append(payload)
        offset = end
    if not compressed or not chunks or chunks[-1][0] != b"IEND" or offset != len(data):
        raise RuntimeError(f"Invalid PNG structure: {source.name}")

    filtered = zlib.decompress(b"".join(compressed))
    optimized = zopfli_zlib.compress(filtered, numiterations=5)
    if zlib.decompress(optimized) != filtered:
        raise RuntimeError(f"Filtered byte mismatch: {source.name}")

    output = bytearray(data[:8])
    written = False
    for kind, payload, raw in chunks:
        if kind == b"IDAT":
            if not written:
                output.extend(chunk(b"IDAT", optimized))
                written = True
        else:
            output.extend(raw)
    target.write_bytes(output)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true", help="replace smaller verified resources")
    args = parser.parse_args()

    root = Path(__file__).resolve().parents[1]
    source = root / "Resources" / "Companion"
    work = root / "artifacts" / ("png-zopfli-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
    candidates = work / "candidates"
    backup = work / "originals"
    candidates.mkdir(parents=True)
    originals = sorted(source.glob("*.png"))
    if not originals:
        raise RuntimeError("No companion PNG resources found")

    rows = []
    for path in originals:
        original_size, original_rgba = rgba_digest(path)
        candidate = candidates / path.name
        recompress_png(path, candidate)
        candidate_size, candidate_rgba = rgba_digest(candidate)
        if candidate_size != original_size or candidate_rgba != original_rgba:
            raise RuntimeError(f"RGBA verification failed: {path.name}")
        before = path.stat().st_size
        after = candidate.stat().st_size
        rows.append({
            "name": path.name,
            "beforeBytes": before,
            "candidateBytes": after,
            "afterBytes": min(before, after),
            "savingsBytes": max(0, before - after),
            "replace": after < before,
            "rgbaSha256": original_rgba,
            "dimensions": list(original_size),
            "pixelVerified": True,
        })
        print(f"{path.name}: {before} -> {after}; saved={max(0, before-after)}; RGBA exact", flush=True)

    try:
        if args.apply:
            backup.mkdir(parents=True)
            for path in originals:
                shutil.copy2(path, backup / path.name)
            for row, path in zip(rows, originals):
                if not row["replace"]:
                    continue
                temporary = path.with_suffix(".png.zopfli-tmp")
                shutil.copy2(candidates / path.name, temporary)
                os.replace(temporary, path)
                final_dimensions, final_rgba = rgba_digest(path)
                if final_rgba != row["rgbaSha256"] or final_dimensions != tuple(row["dimensions"]):
                    raise RuntimeError(f"Final RGBA verification failed: {path.name}")
                if path.stat().st_size != row["afterBytes"]:
                    raise RuntimeError(f"Final size verification failed: {path.name}")
    except Exception:
        if args.apply:
            for path in originals:
                saved = backup / path.name
                if saved.exists():
                    shutil.copy2(saved, path)
        raise

    before_total = sum(row["beforeBytes"] for row in rows)
    after_total = sum(row["afterBytes"] for row in rows)
    report = {
        "applied": args.apply,
        "method": "Zopfli IDAT recompression; original PNG filters and all non-IDAT chunks preserved",
        "numiterations": 5,
        "fileCount": len(rows),
        "replacedCount": sum(1 for row in rows if row["replace"] and args.apply),
        "beforeBytes": before_total,
        "afterBytes": after_total,
        "savingsBytes": before_total - after_total,
        "savingsPercent": round((before_total - after_total) * 100 / before_total, 2),
        "allRgbaVerified": True,
        "backupDirectory": str(backup) if args.apply else None,
        "files": rows,
    }
    report_path = work / "report.json"
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({key: value for key, value in report.items() if key != "files"}, ensure_ascii=False))
    print(f"REPORT={report_path}")


if __name__ == "__main__":
    main()
