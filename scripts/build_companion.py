"""Build embedded transparent companion strips from a v3/v4 PNG frame pack.

Build-time only: Python + Pillow are not needed by the compiled application.
"""
import argparse
import hashlib
import json
from pathlib import Path
from PIL import Image

TIMING_MANIFEST = Path(__file__).resolve().parents[1] / "Resources" / "Companion" / "animations.json"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    source = args.source.resolve()
    output = args.output.resolve()
    manifest = json.loads((source / "manifest.json").read_text(encoding="utf-8"))
    if manifest.get("canvas", {}).get("width") != 512 or manifest.get("canvas", {}).get("height") != 768:
        raise ValueError("The source canvas must be 512 x 768.")
    output.mkdir(parents=True, exist_ok=True)
    durations = {}
    actions = list(json.loads(TIMING_MANIFEST.read_text(encoding="utf-8"))["animations"])
    for name in actions:
        item = manifest["animations"][name]
        frames = item["frames"]
        timing = item["frameDurationsMs"]
        if not frames or len(frames) != len(timing) or len(frames) != item["frameCount"]:
            raise ValueError(name + ": invalid manifest counts")
        if any(not isinstance(value, int) or value < 50 or value > 60000 for value in timing):
            raise ValueError(name + ": invalid frame duration")
        digest = hashlib.sha256((source / item["file"]).read_bytes()).hexdigest()
        if digest != item["sha256"]:
            raise ValueError(name + ": source GIF hash mismatch")
        strip = Image.new("RGBA", (256 * len(frames), 384), (0, 0, 0, 0))
        for index, relative in enumerate(frames):
            path = (source / relative).resolve()
            path.relative_to(source)
            with Image.open(path) as frame:
                if frame.size != (512, 768) or frame.mode != "RGBA":
                    raise ValueError(relative + ": expected an RGBA 512 x 768 PNG")
                frame = frame.resize((256, 384), Image.Resampling.LANCZOS)
                if frame.getchannel("A").getextrema()[1] == 0:
                    raise ValueError(relative + ": empty frame")
                strip.paste(frame, (index * 256, 0))
        strip.save(output / (name + ".png"), optimize=True)
        durations[name] = {"frameDurationsMs": timing}
        print(name + ": " + str(len(frames)) + " frames")
    (output / "animations.json").write_text(json.dumps(
        {"animations": durations}, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    print("Embedded strips: " + str(sum(path.stat().st_size for path in output.glob("*.png"))) + " bytes")


if __name__ == "__main__":
    main()
