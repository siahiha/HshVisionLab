"""Read the existing source model access key without logging or persisting it."""
import hashlib
import os
from pathlib import Path
import re


def read_parent_model_key(source_root: Path) -> bytes:
    license_value = os.environ.get("HSH_DETECTION_LICENSE")
    if license_value is None:
        source = source_root / "HshDetectionEngin.Abstractions/Models/ProtectedModelPackage.cs"
        match = re.search(r'const\s+string\s+DevelopmentLicense\s*=\s*"([^"\r\n]+)"', source.read_text(encoding="utf-8-sig"))
        if not match:
            raise RuntimeError("The source model access contract is not available.")
        license_value = match.group(1)
    return hashlib.sha256(license_value.encode("utf-8")).digest()
