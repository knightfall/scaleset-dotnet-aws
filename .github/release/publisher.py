"""Publish a new immutable release from the already verified production bundle."""

from contextlib import closing
from datetime import datetime, timezone
from http.client import HTTPSConnection
import json
import os
from pathlib import Path
import re
import sys

from candidate import CHECKSUMS, MANIFEST, MAX_PROMOTION_AGE, checksum_text, payload_names, sha256, timestamp


REPOSITORY = "knightfall/scaleset-dotnet-aws"
REPO = f"/repos/{REPOSITORY}"


def require(condition):
    if not condition:
        raise ValueError("Publisher evidence did not match.")


def identifier(value):
    require(type(value) is int and value > 0)
    return value


def check_pat_expiry(header, now):
    require(isinstance(header, str))
    expires = timestamp(header.replace(" UTC", "+00:00"))
    require(now < expires <= now + MAX_PROMOTION_AGE)


def github(path, method="GET", *, data=None, asset=None):
    # Fixed hosts only. Never follow a redirect or use a URL from a response.
    if path == "/user" or path.startswith(f"{REPO}/releases"):
        token = os.environ["RELEASE_PUBLISHER_PAT"]
        require(re.fullmatch(r"github_pat_[A-Za-z0-9_]+", token))
    else:
        require(method == "GET" and asset is None)
        token = os.environ["ACTIONS_READ_TOKEN"]
    headers = {"Authorization": f"Bearer {token}", "User-Agent": "scaleset-release",
               "Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2026-03-10"}
    host = "uploads.github.com" if asset else "api.github.com"
    with closing(HTTPSConnection(host, timeout=120)) as client:
        if asset:
            headers.update({"Content-Length": str(asset.stat().st_size), "Content-Type": "application/octet-stream"})
            with asset.open("rb") as stream:
                client.request(method, path, stream, headers)
        else:
            headers["Content-Type"] = "application/json"
            client.request(method, path, json.dumps(data) if data else None, headers)
        response = client.getresponse()
        require(response.status == (201 if method == "POST" else 200))
        if path == "/user":
            check_pat_expiry(response.getheader("GitHub-Authentication-Token-Expiration"), datetime.now(timezone.utc))
        return json.load(response)


def pages(api, path):
    page = 1
    while True:
        rows = api(f"{REPO}/{path}{'&' if '?' in path else '?'}per_page=100&page={page}")
        require(isinstance(rows, list) and len(rows) <= 100)
        yield from rows
        if len(rows) < 100:
            return
        page += 1


def check_writers(api, env):
    # Approval history is scoped to a run, not to a rerun attempt.
    require(env["GITHUB_RUN_ATTEMPT"] == "1")
    dispatcher = identifier(int(env["GITHUB_ACTOR_ID"]))
    publisher = api("/user")
    require(publisher["type"] == "User" and identifier(publisher["id"]) == dispatcher)
    repository = api(REPO)
    owner = repository["owner"]
    require(repository["full_name"] == REPOSITORY and owner["type"] == "User"
            and identifier(owner["id"]) == dispatcher)
    production = api(f"{REPO}/environments/production")
    require(production["can_admins_bypass"] is False)
    rule, = [r for r in production["protection_rules"] if r["type"] == "required_reviewers"]
    reviewers = rule["reviewers"]
    approval, = api(f"{REPO}/actions/runs/{identifier(int(env['GITHUB_RUN_ID']))}/approvals")
    target, = approval["environments"]
    approver = identifier(approval["user"]["id"])
    require(approval["state"] == "approved"
            and target["name"] == "production" and identifier(target["id"]) == identifier(production["id"])
            and any(r["type"] == "User" and identifier(r["reviewer"]["id"]) == approver for r in reviewers))
    if env["RELEASE_TAG"] == "v0.1.0-rc.1":
        # The one owner-reviewed RC still needs an actual production approval.
        require(identifier(repository["id"]) == 1468705707 and dispatcher == approver == 1456008
                and rule["prevent_self_review"] is False and len(reviewers) == 1)
    else:
        require(rule["prevent_self_review"] is True and approver != dispatcher)

    # During the owner-reviewed RC the dispatcher must be the only writer.
    custodian = False
    for user in pages(api, "collaborators?affiliation=all"):
        identity = identifier(user["id"])
        role = user["role_name"]
        grants = user["permissions"]
        require(role in ("read", "triage", "write", "maintain", "admin")
                and all(type(grants[k]) is bool for k in ("push", "maintain", "admin")))
        if role in ("write", "maintain", "admin") or grants["push"] or grants["maintain"] or grants["admin"]:
            require(user["type"] == "User" and identity in (dispatcher, approver))
            if grants["admin"] or role == "admin":
                require(identity == dispatcher and grants["admin"] and role == "admin")
                custodian = True
    require(custodian)


def check_target(api, env, draft_id=None):
    check_writers(api, env)
    tag, commit = env['RELEASE_TAG'], env['GITHUB_SHA']
    matches = [identifier(r["id"]) for r in pages(api, "releases") if r["tag_name"] == tag]
    require(matches == ([] if draft_id is None else [draft_id]))
    main = api(f"{REPO}/git/ref/heads/main")
    require(main["ref"] == "refs/heads/main" and main["object"]["type"] == "commit"
            and main["object"]["sha"] == commit)
    refs = api(f"{REPO}/git/matching-refs/tags/{tag}")
    require(isinstance(refs, list) and all(r["ref"] != f"refs/tags/{tag}" for r in refs))


def verified_files(directory, env):
    manifest = directory / MANIFEST
    require(sha256(manifest) == env["CANDIDATE_MANIFEST_SHA256"])
    data = json.loads(manifest.read_bytes())
    require(data["commit"] == env["GITHUB_SHA"] and str(data["runId"]) == env["CANDIDATE_RUN_ID"]
            and str(data["runAttempt"]) == env["CANDIDATE_ATTEMPT"])
    assets = data["assets"]
    require(set(assets) == payload_names()
            and (directory / CHECKSUMS).read_bytes() == checksum_text(directory, assets).encode())
    files = {}
    for name in sorted(payload_names() | {MANIFEST, CHECKSUMS}):
        path = directory / name
        require(path.is_file() and not path.is_symlink())
        digest, size = sha256(path), path.stat().st_size
        if name in assets:
            require(assets[name] == {"sha256": digest, "size": size})
        files[name] = (size, f"sha256:{digest}")
    return files


def publish(api, directory, env):
    tag, commit = env["RELEASE_TAG"], env["GITHUB_SHA"]
    require(env["GITHUB_REPOSITORY"] == REPOSITORY and env["GITHUB_REF"] == "refs/heads/main")
    require(re.fullmatch(r"v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?", tag))
    files = verified_files(directory, env)
    check_target(api, env)
    prerelease = "-" in tag
    notes = (f"Verified controller candidate run {env['CANDIDATE_RUN_ID']}, attempt {env['CANDIDATE_ATTEMPT']}, "
             f"artifact {env['ARTIFACT_ID']}. Manifest SHA-256: `{env['CANDIDATE_MANIFEST_SHA256']}`.")
    created = api(f"{REPO}/releases", "POST", data={
        "tag_name": tag, "target_commitish": commit, "draft": True, "prerelease": prerelease,
        "body": notes, "generate_release_notes": True,
    })
    draft_id = identifier(created["id"])
    path = f"{REPO}/releases/{draft_id}"
    uploaded = {}

    def verify(release, draft):
        require(identifier(release["id"]) == draft_id and release["draft"] is draft
                and release["author"]["type"] == "User" and identifier(release["author"]["id"]) == int(env["GITHUB_ACTOR_ID"])
                and release["tag_name"] == tag
                and release["target_commitish"] == commit and release["prerelease"] is prerelease)
        assets = release["assets"]
        require(len(assets) == len(uploaded))
        for item in assets:
            name = item["name"]
            require(item["state"] == "uploaded" and identifier(item["id"]) == uploaded[name]
                    and (item["size"], item["digest"]) == files[name])
        require(set(uploaded) == {item["name"] for item in assets})

    verify(created, True)
    for name in files:
        item = api(f"{path}/assets?name={name}", "POST", asset=directory / name)
        require(item["name"] == name and item["state"] == "uploaded"
                and (item["size"], item["digest"]) == files[name])
        uploaded[name] = identifier(item["id"])
    require(len(set(uploaded.values())) == len(files))

    check_target(api, env, draft_id)
    verify(api(path), True)
    api(path, "PATCH", data={"draft": False, "make_latest": "false" if prerelease else "true"})
    published = api(path)
    verify(published, False)
    require(published["immutable"] is True)
    ref = api(f"{REPO}/git/ref/tags/{tag}")
    require(ref["ref"] == f"refs/tags/{tag}" and ref["object"]["type"] == "commit"
            and ref["object"]["sha"] == commit)


if __name__ == "__main__":
    try:
        publish(github, Path(sys.argv[1]), os.environ)
    except Exception:
        # Responses and exceptions may include private settings or credentials.
        sys.exit("Publication stopped. Inspect the release, assets and tag before any manual recovery.")
