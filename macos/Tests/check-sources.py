"""Keep Xcode's Tickumo target and the command-line build in sync."""
import json
import plistlib
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path


root = Path(__file__).resolve().parents[1]
project = json.loads(subprocess.check_output([
    "plutil", "-convert", "json", "-o", "-", root / "Tickumo.xcodeproj/project.pbxproj"
]))
objects = project["objects"]
app = objects[project["rootObject"]]
paths = {}


def collect(group, directory):
    for item in objects[group]["children"]:
        obj = objects[item]
        path = directory / obj.get("path", "")
        if obj["isa"] == "PBXGroup":
            collect(item, path)
        elif obj.get("sourceTree") == "<group>":
            paths[item] = path


collect(app["mainGroup"], root)
target_id = next(t for t in app["targets"] if objects[t]["name"] == "Tickumo")
target = objects[target_id]
sources = next(objects[p] for p in target["buildPhases"] if objects[p]["isa"] == "PBXSourcesBuildPhase")
xcode = [paths[objects[f]["fileRef"]] for f in sources["files"]]
disk = set((root / "Tickumo").rglob("*.swift"))
# build.sh includes the entry point and one level of feature directories.
cli = {root / "Tickumo/Tickumo.swift", *root.glob("Tickumo/*/*.swift")}
for name, files in (("Xcode", xcode), ("build.sh", cli)):
    if len(files) != len(set(files)) or set(files) != disk:
        raise SystemExit(f"{name} source mismatch. Missing {sorted(disk - set(files))}, "
                         f"unexpected {sorted(set(files) - disk)}, duplicates {len(files) - len(set(files))}")
print(f"PASS — Xcode and build.sh include all {len(disk)} app sources exactly once")

scheme = ET.parse(root / "Tickumo.xcodeproj/xcshareddata/xcschemes/Tickumo.xcscheme")
refs = scheme.findall(".//BuildableReference")
if not refs or not all(r.get("BlueprintIdentifier") == target_id and r.get("BuildableName") == "Tickumo.app"
                       and r.get("ReferencedContainer") == "container:Tickumo.xcodeproj" for r in refs):
    raise SystemExit("The shared scheme references a different target or product")
if scheme.find("ArchiveAction").get("buildConfiguration") != "Release":
    raise SystemExit("Archive must build the Release configuration")
configs = objects[target["buildConfigurationList"]]["buildConfigurations"]
settings = next(objects[key]["buildSettings"] for key in configs if objects[key]["name"] == "Release")
plist = plistlib.loads((root / "Tickumo/Info.plist").read_bytes())
for key, expected in {"PRODUCT_BUNDLE_IDENTIFIER": plist["CFBundleIdentifier"],
                      "MACOSX_DEPLOYMENT_TARGET": plist["LSMinimumSystemVersion"],
                      "INFOPLIST_FILE": "Tickumo/Info.plist", "ENABLE_HARDENED_RUNTIME": "YES"}.items():
    if settings.get(key) != expected:
        raise SystemExit(f"Incorrect Release setting {key}")
if not any("scripts/resources.sh" in objects[phase].get("shellScript", "") for phase in target["buildPhases"]):
    raise SystemExit("Shared resource phase missing from Xcode target")
print("PASS — shared scheme, Release settings, bundle ID, deployment target and resource phase")
