#!/usr/bin/env python3
"""Validate an offline SDK PublishContainer archive against the tested controller assembly."""

import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import tarfile


CONTROLLER_DLL = "Knightfall.ScaleSet.Aws.Controller.dll"
OCI_MANIFEST = "application/vnd.oci.image.manifest.v1+json"
BASE_DIGESTS = {
    "amd64": "sha256:a3d371612b0bae49b72f9d625332a439fc739366ac56a0a7702fc09591a13ac2",
    "arm64": "sha256:6e4f3b2dabb8bc0fac9a009e183690b400fe236d0b344335e7d17a0608cea363",
}
# Ordered compressed layer digests from the two Microsoft manifests above.
BASE_LAYERS = {
    "amd64": [
        "sha256:2acb442ec5c31a1f3acf959b6a22cddd93e18f0d6f7c5ff454cf5971600fbd81",
        "sha256:be6a9824b24c3d221e31a733e1204ed1c79f68ddd607beb2aef71a035893b8e4",
        "sha256:afa5ff1b55dae60839eb868a022fa6d281491f3f2a4125abd1c0072fd65657a5",
        "sha256:01157755bce129878f3622ef07be8b6f4f1ba07d96e8f6aaffdc9211c648d39b",
        "sha256:46f7dbfc6e1ff908fe0fb8b850c6a0de1b9f59a281388c27752e5f2dce68b787",
    ],
    "arm64": [
        "sha256:3e0f76d4a5cdab9d7674dc1e068ef3dadcb069e40e0e4e7090524d27c742e12b",
        "sha256:8676a6fa4474c21421dcfe51d370feffb923457f274a354f7093d3f1fc545fd6",
        "sha256:c005903f2a8cbf888c93e0e65860dc900d9cc71071f6e6eb49c90852f33e5189",
        "sha256:9f46ae3e52b762f7bf3d4ac89c11060cb2d300afe1ed6e53f55d80c3c738fb0b",
        "sha256:c918a1bfd4d526906b79da54863db763dd56cde5db2f31887f88afecce28d862",
    ],
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def blob_path(descriptor):
    algorithm, digest = descriptor["digest"].split(":", 1)
    require(algorithm == "sha256" and len(digest) == 64, "Expected an OCI SHA-256 descriptor.")
    return f"blobs/{algorithm}/{digest}"


def digest_stream(contents):
    digest = hashlib.sha256()
    for block in iter(lambda: contents.read(1_048_576), b""):
        digest.update(block)
    return digest.hexdigest()


def verify_blob(archive, descriptor):
    member = archive.getmember(blob_path(descriptor))
    require(member.isfile() and member.size == descriptor["size"], "OCI blob size differs from its descriptor.")
    with archive.extractfile(member) as contents:
        actual = digest_stream(contents)
    require("sha256:" + actual == descriptor["digest"], "OCI blob digest differs from its descriptor.")


def read_json(archive, name):
    with archive.extractfile(name) as contents:
        return json.load(contents)


def verify_application(archive, descriptor, assembly):
    managed_assembly = PurePosixPath("app", CONTROLLER_DLL)
    with archive.extractfile(blob_path(descriptor)) as contents:
        with tarfile.open(fileobj=contents, mode="r|*") as layer:
            found = False
            for member in layer:
                path = PurePosixPath(member.name.lstrip("/"))
                require(path.parts and path.parts[0] == "app"
                        and ".." not in path.parts and not any(part.startswith(".") for part in path.parts),
                        f"Unexpected application layer path {member.name}.")
                require(member.isdir() or member.isfile(), "The application layer must not use links or device nodes.")
                if member.isfile():
                    require(path.suffix in {".dll", ".json", ".pdb", ".xml"},
                            f"Unexpected application layer file {member.name}.")
                if path == managed_assembly:
                    require(not found and member.isfile(), "The controller DLL must be one regular file.")
                    with layer.extractfile(member) as image_assembly, assembly.open("rb") as tested_assembly:
                        require(digest_stream(image_assembly) == digest_stream(tested_assembly),
                                "The OCI controller assembly differs from the schema-tested build.")
                    found = True
            require(found, "The OCI application layer is missing the controller DLL.")


def verify_image(path, architecture, assembly):
    with tarfile.open(path, mode="r:*") as archive:
        require(read_json(archive, "oci-layout")["imageLayoutVersion"] == "1.0.0", "Expected an OCI image layout.")
        images = read_json(archive, "index.json")["manifests"]
        require(len(images) == 1 and images[0]["mediaType"] == OCI_MANIFEST, "Expected one OCI platform manifest.")
        image = images[0]
        verify_blob(archive, image)
        manifest = read_json(archive, blob_path(image))
        verify_blob(archive, manifest["config"])
        config = read_json(archive, blob_path(manifest["config"]))
        require(config["os"] == "linux" and config["architecture"] == architecture,
                "OCI platform does not match the selected Linux architecture.")
        execution = config["config"]
        require(execution["Labels"]["org.opencontainers.image.base.digest"] == BASE_DIGESTS[architecture],
                "The image selected a different pinned chiseled base.")
        require(execution["User"] == "1654", "The image must run as the chiseled non-root UID.")
        require(execution["WorkingDir"].rstrip("/") == "/app", "Unexpected image working directory.")
        require(execution["Entrypoint"] == ["dotnet", f"/app/{CONTROLLER_DLL}"], "Expected the shellless .NET entry point.")
        require("DOTNET_EnableDiagnostics_IPC=0" in execution["Env"], "The image must not need a diagnostics socket.")
        layers = manifest["layers"]
        require([layer["digest"] for layer in layers[:-1]] == BASE_LAYERS[architecture],
                "Expected the reviewed base layers in order and one separate application layer.")
        for layer in layers:
            verify_blob(archive, layer)
        verify_application(archive, layers[-1], assembly)
        return image["digest"]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("architecture", choices=tuple(BASE_DIGESTS))
    parser.add_argument("--assembly", type=Path, required=True)
    args = parser.parse_args()
    print(verify_image(args.archive, args.architecture, args.assembly))
