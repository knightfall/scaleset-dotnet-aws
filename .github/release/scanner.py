"""Install only the reviewed Linux scanner release for this architecture."""

import argparse
import hashlib
from pathlib import Path
import subprocess
import tarfile
import tempfile

# The archive hashes come from the published Anchore checksums. The second
# hash pins the regular file extracted from each independently reviewed archive.
VERSIONS = {"grype": "0.122.1", "syft": "1.57.2"}
DIGESTS = {
    ("grype", "amd64"): (
        "f1ba7e2917ee1395618de20a98da0aa7c0fb1788927797651047c50502a37538",
        "322a7839c1c9f6c1b6ac0aa6b61a7d94139b7f24780b82a05b63caab56d4286b"),
    ("grype", "arm64"): (
        "819e5be3d9516432fedb7b6b56df7306c3a16607606dfc05826eefbb00e471da",
        "bd313717cfe7fa6807fed57942b661b02aa1709c77faaf3079a9b217b3a3d98c"),
    ("syft", "amd64"): (
        "ad92bd3ec1b94a3df01d4d0aec199afa9c42b72e86da436ff5f837914d32706b",
        "17cc40c1e40dbfdeb8c84b6d9928909bceb793f22e8a8023ef408625f1d96ec5"),
    ("syft", "arm64"): (
        "8efe605309c98798e1ee0cffdcf8c05ca26819b4cd44c0b03650f1e963e9bdb6",
        "2bbe674996bbe831dcc68fa50b0c5e68acd728c5d9da7cc68d88713a9ef6b748"),
}


def install(archive, name, architecture, destination):
    archive_digest, executable_digest = DIGESTS[name, architecture]
    with archive.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != archive_digest:
            raise ValueError("Unexpected scanner archive SHA-256.")
        stream.seek(0)
        with tarfile.open(fileobj=stream, mode="r:gz") as package:
            member = package.getmember(name)
            if not member.isfile():
                raise ValueError("Expected a regular scanner executable.")
            with package.extractfile(member) as executable:
                content = executable.read()
    if hashlib.sha256(content).hexdigest() != executable_digest:
        raise ValueError("Unexpected scanner executable SHA-256.")
    with destination.open("xb") as output:
        output.write(content)
    destination.chmod(0o500)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tool", choices=VERSIONS)
    parser.add_argument("architecture", choices=("amd64", "arm64"))
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    version = VERSIONS[args.tool]
    url = (f"https://github.com/anchore/{args.tool}/releases/download/v{version}/"
           f"{args.tool}_{version}_linux_{args.architecture}.tar.gz")
    with tempfile.TemporaryDirectory() as temporary:
        bundle = Path(temporary) / "scanner.tar.gz"
        subprocess.run(["curl", "--proto", "=https", "--fail", "--location", "--silent", "--show-error",
                        "--retry", "2", "--output", str(bundle), url], check=True)
        install(bundle, args.tool, args.architecture, args.destination)
