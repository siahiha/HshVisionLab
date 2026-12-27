"""Provision the existing model key to one debug app through stdin, never through an APK or log."""
import argparse
import base64
from pathlib import Path
import subprocess
from model_access import read_parent_model_key


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--adb", type=Path, required=True)
    parser.add_argument("--device", required=True)
    parser.add_argument("--source-root", type=Path, default=Path(__file__).resolve().parents[3])
    args = parser.parse_args()
    package = "ir.hshvision.recognize"

    def adb(*arguments: str, payload: bytes | None = None) -> bytes:
        result = subprocess.run([str(args.adb), "-s", args.device, *arguments], input=payload,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)
        if result.returncode:
            raise RuntimeError("Device model provisioning failed.")
        return result.stdout

    adb("shell", "am", "force-stop", package)
    adb("shell", "run-as", package, "mkdir", "-p", "files/model-access")
    # No key appears in process arguments, files on the computer, or tool output.
    key = read_parent_model_key(args.source_root)
    adb("shell", "-T", "run-as", package, "sh", "-c",
        "'umask 077; base64 -d > files/model-access/pending.key.tmp && mv files/model-access/pending.key.tmp files/model-access/pending.key'",
        payload=base64.b64encode(key) + b"\n")
    del key
    size = adb("shell", "run-as", package, "wc", "-c", "files/model-access/pending.key").decode("ascii").split()[0]
    if size != "32":
        raise RuntimeError("Device model provisioning failed.")
    print("Model access provisioned to the app private directory; Android Keystore import occurs on first use.")


if __name__ == "__main__":
    try:
        main()
    except Exception:
        raise SystemExit("Model access provisioning failed. Verify the connected debug app and source model access.") from None
