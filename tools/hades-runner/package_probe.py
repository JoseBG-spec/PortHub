"""Package the private Hades test activity. No game files are put in the APK."""
import argparse
import os
from pathlib import Path
from subprocess import run
from zipfile import ZipFile

parser = argparse.ArgumentParser()
parser.add_argument("build", type=Path, help="Android CMake build directory")
parser.add_argument("--sdk", type=Path, default=os.environ.get("ANDROID_HOME"))
parser.add_argument("--tools", default="36.0.0")
parser.add_argument("--ndk", default="28.2.13676358")
args = parser.parse_args()
if not args.sdk:
    parser.error("Set ANDROID_HOME or pass --sdk")
args.sdk = args.sdk.resolve()
tools = args.sdk / "build-tools" / args.tools
ndk = args.sdk / "ndk" / args.ndk
host, = (ndk / "toolchains/llvm/prebuilt").glob("*-x86_64")
out = args.build.resolve()
manifest = Path(__file__).with_name("AndroidManifest.xml").resolve()


def execute(*cmd):
    run(cmd, cwd=out, check=True)


execute(host / "bin/llvm-strip", "-o", "probe.so", "libhadesprobe.so")
execute(tools / "aapt2", "link", "-I", args.sdk / "platforms/android-36/android.jar",
        "--manifest", manifest, "-o", "unsigned.apk")
with ZipFile(out / "unsigned.apk", "a") as apk:
    apk.write(out / "probe.so", "lib/arm64-v8a/libhadesprobe.so")
execute(tools / "zipalign", "-f", "4", "unsigned.apk", "aligned.apk")
if not (out / "probe.jks").exists():
    execute("keytool", "-genkeypair", "-keystore", "probe.jks", "-storepass", "android",
            "-keypass", "android", "-alias", "debug", "-keyalg", "RSA",
            "-dname", "CN=PortHub Test", "-validity", "90")
execute("java", "-jar", tools / "lib/apksigner.jar", "sign", "--ks", "probe.jks",
        "--ks-pass", "pass:android", "--out", "hades-probe.apk", "aligned.apk")
