"""Stage an owned Steam installation in the debug APK's private files directory."""
import argparse
from pathlib import Path
import subprocess
import tarfile

parser = argparse.ArgumentParser()
parser.add_argument("serial")
parser.add_argument("game", type=Path)
parser.add_argument("build", type=Path)
parser.add_argument("--no-video", action="store_true", help="Diagnose startup without Bink animation")
args = parser.parse_args()
package = "dev.porthub.hadesprobe"
adb = ["adb", "-s", args.serial, "shell"]
root = args.game
inputs = {
    "Hades.exe": root / "x64Vk/Hades.exe",
    "EngineWin64sv.dll": root / "x64Vk/EngineWin64sv.dll",
    "stub-x64": args.build / "stub-x64",
}
if not args.no_video:
    inputs["bink2w64.dll"] = root / "x64Vk/bink2w64.dll"
for folder in ["Scripts", "Game", "Maps", "Subtitles", "Win/Fonts/en", "Win/Maps",
               "Movies/720p", "Win/Packages/720p", "Win/EffectsForgeVulkan"]:
    inputs["Content/" + folder] = root / "Content" / folder
for path in inputs.values():
    if not path.exists():
        parser.error(f"Missing {path}")

subprocess.run(adb + ["am", "force-stop", package], check=True)
subprocess.run(adb + ["run-as", package, "mkdir", "-p", "files"], check=True)
if args.no_video:
    subprocess.run(adb + ["run-as", package, "rm", "-f", "files/bink2w64.dll"], check=True)
with subprocess.Popen(adb + ["-T", "run-as", package, "tar", "-xf", "-", "-C", "files"],
                      stdin=subprocess.PIPE) as proc:
    with proc.stdin, tarfile.open(mode="w|", fileobj=proc.stdin, format=tarfile.GNU_FORMAT) as archive:
        for name, path in inputs.items():
            archive.add(path, arcname=name)
    if proc.wait():
        raise SystemExit("Device staging failed")
subprocess.run(adb + ["run-as", package, "chmod", "700", "files/stub-x64"], check=True)
