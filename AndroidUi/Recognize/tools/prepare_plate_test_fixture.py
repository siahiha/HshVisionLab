"""Extract licensed research examples for the instrumentation APK, never for production camera input."""
import json
from pathlib import Path
import shutil
import requests
from PIL import Image


def main():
    project = Path(__file__).resolve().parents[1]
    cache = project / "artifacts/reports/plate-research"
    cache.mkdir(parents=True, exist_ok=True)
    for name in ("license-plate.jpg", "LICENSE"):
        destination = cache / name
        if not destination.is_file():
            response = requests.get("https://raw.githubusercontent.com/mut-deep/IR-LPR/main/" + name, timeout=30)
            response.raise_for_status(); destination.write_bytes(response.content)
    assets = project / "app/src/androidTest/assets"
    assets.mkdir(parents=True, exist_ok=True)
    for source, name in (("files/11.png", "anpr-11.png"), ("LICENSE", "anpr-LICENSE")):
        destination = cache / name
        if not destination.is_file():
            response = requests.get("https://raw.githubusercontent.com/barzansaeedpour/ANPR-YOLOv8/main/" + source, timeout=30)
            response.raise_for_status(); destination.write_bytes(response.content)
    Image.open(cache / "anpr-11.png").crop((180,180,730,600)).save(assets / "iran-car.jpg", quality=98)
    Image.open(cache / "license-plate.jpg").crop((28, 252, 228, 306)).save(assets / "iran-plate.jpg", quality=98)
    shutil.copyfile(cache / "LICENSE", assets / "IR-LPR-LICENSE.txt")
    shutil.copyfile(cache / "anpr-LICENSE", assets / "ANPR-YOLOv8-LICENSE.txt")
    (cache / "fixture-provenance.json").write_text(json.dumps({
        "source": "https://github.com/mut-deep/IR-LPR", "license": "GPL-3.0",
        "testOnly": True, "plateCrop": [28,252,228,306],
        "vehicleSource": "https://github.com/barzansaeedpour/ANPR-YOLOv8/blob/main/files/11.png",
        "vehicleLicense": "MIT", "vehicleCrop": [180,180,730,600]
    }, indent=2) + "\n", encoding="utf-8")
    print("Research fixtures prepared only for the instrumentation test APK.")


if __name__ == "__main__":
    main()
