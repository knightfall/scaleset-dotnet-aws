"""Check the resolved SDK before CI or a native candidate restores packages."""

import json
from pathlib import Path
import re
import subprocess


def supported(version):
    sdk = json.loads((Path(__file__).resolve().parents[2] / "global.json").read_text())["sdk"]
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        return False
    major, minor, patch = map(int, version.split("."))
    required_major, required_minor, floor = map(int, sdk["version"].split("."))
    return ((major, minor) == (required_major, required_minor)
            and patch // 100 == floor // 100 and patch >= floor)


if __name__ == "__main__":
    resolved = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    if not supported(resolved):
        raise SystemExit("Install the stable .NET SDK required by global.json or a newer patch in that feature band.")
    print(f"Verified .NET SDK {resolved}")
