"""Exercise the publisher with local GitHub API responses only."""

from copy import deepcopy
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from candidate import CHECKSUMS, MANIFEST, checksum_text, payload_names, sha256
from publisher import REPO, REPOSITORY, check_pat_expiry, github, publish


def collaborator(identity, role):
    return {"id": identity, "type": "User", "role_name": role,
            "permissions": {"push": role in ("write", "maintain", "admin"),
                            "maintain": role in ("maintain", "admin"), "admin": role == "admin"}}


class PublisherCredentialTests(unittest.TestCase):
    def test_requires_a_finite_expiry_within_the_promotion_window(self):
        now = datetime(2026, 12, 16, 12, tzinfo=timezone.utc)
        for valid in ("2026-12-17 12:00:00 UTC", "2026-12-17 00:00:00 +1100", "2026-12-19T12:00:00Z"):
            check_pat_expiry(valid, now)
        for value in (None, "", "not-a-date", "2026-12-17 12:00:00", "2026-12-16 12:00:00 UTC",
                      "2026-12-15T12:00:00Z", "2026-12-19 12:00:01 +0000"):
            with self.subTest(expiry=value), self.assertRaises(ValueError):
                check_pat_expiry(value, now)

    @patch("publisher.HTTPSConnection")
    def test_rejects_non_pat_credentials_before_sending_a_request(self, connection):
        for value in ("", "ghp_classic", "ghs_installation", "github_pat_", "github_pat_test\nother"):
            with patch.dict(os.environ, {"RELEASE_PUBLISHER_PAT": value}, clear=True), self.assertRaises(ValueError):
                github("/user")
        connection.assert_not_called()

    @patch("publisher.HTTPSConnection")
    def test_only_identity_and_release_calls_receive_the_pat(self, connection):
        client = connection.return_value
        expiry = (datetime.now(timezone.utc) + timedelta(hours=1)).strftime("%Y-%m-%d %H:%M:%S UTC")
        with patch.dict(os.environ, {"RELEASE_PUBLISHER_PAT": "github_pat_fixture", "ACTIONS_READ_TOKEN": "reader"},
                        clear=True):
            for path, credential in (("/user", "github_pat_fixture"), (f"{REPO}/releases/27", "github_pat_fixture"),
                                     (f"{REPO}/actions/runs/1/approvals", "reader"),
                                     (f"{REPO}/environments/production", "reader"),
                                     (f"{REPO}/collaborators?affiliation=all", "reader")):
                response = client.getresponse.return_value
                response.status = 200
                response.read.return_value = b"{}"
                response.getheader.return_value = expiry
                github(path)
                self.assertEqual("api.github.com", connection.call_args.args[0])
                self.assertEqual(f"Bearer {credential}", client.request.call_args.args[3]["Authorization"])
            response.getheader.assert_called_once_with("GitHub-Authentication-Token-Expiration")
            response.getheader.return_value = None
            with self.assertRaises(ValueError):
                github("/user")


class PublisherTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.env = dict(GITHUB_REPOSITORY=REPOSITORY, GITHUB_REF="refs/heads/main", GITHUB_SHA="1" * 40,
                        GITHUB_ACTOR_ID="99", GITHUB_RUN_ID="54321", GITHUB_RUN_ATTEMPT="1",
                        RELEASE_TAG="v1.0.0-alpha.1",
                        CANDIDATE_RUN_ID="12345", CANDIDATE_ATTEMPT="2", ARTIFACT_ID="42")
        self.env["CANDIDATE_MANIFEST_SHA256"] = self.bundle(2)
        self.custodian = collaborator(99, "admin")
        self.writer = collaborator(12, "write")
        self.reviewers = [{"type": "User", "reviewer": {"id": i}} for i in (12, 13)]
        self.approval = {"environments": [{"id": 3, "name": "production"}],
                         "user": {"id": 12}, "state": "approved"}
        self.members = [self.custodian, self.writer, collaborator(13, "triage")]
        self.publisher = {"id": 99, "type": "User"}
        self.repository = {"full_name": REPOSITORY, "id": 1468705707, "owner": dict(self.publisher)}
        self.rule = {"type": "required_reviewers", "prevent_self_review": True, "reviewers": self.reviewers}
        self.production = {"id": 3, "can_admins_bypass": False, "protection_rules": [self.rule]}
        self.refs = []
        self.others = []
        self.head = self.env["GITHUB_SHA"]
        self.draft = None
        self.patches = []
        self.after_upload = lambda: None
        self.change_author = False
        self.ambiguous = False

    def bundle(self, attempt):
        assets = {}
        for name in payload_names():
            path = self.directory / name
            path.write_bytes(f"{name} in build {attempt}".encode())
            assets[name] = {"size": path.stat().st_size, "sha256": sha256(path)}
        manifest = self.directory / MANIFEST
        manifest.write_text(json.dumps(dict(commit=self.env["GITHUB_SHA"], runId=12345,
                                            runAttempt=attempt, assets=assets)))
        (self.directory / CHECKSUMS).write_text(checksum_text(self.directory, assets))
        return sha256(manifest)

    def api(self, path, method="GET", *, data=None, asset=None):
        tag = self.env["RELEASE_TAG"]
        if path == "/user":
            return self.publisher
        self.assertTrue(path.startswith(REPO))
        suffix = path[len(REPO):]
        if method == "GET":
            if suffix == "/environments/production":
                return self.production
            if suffix == "/actions/runs/54321/approvals":
                return [self.approval]
            if not suffix:
                return self.repository
            if suffix.startswith("/collaborators?affiliation=all&per_page=100&page="):
                page = int(suffix.rsplit("=", 1)[1])
                return self.members[(page-1)*100:page*100]
            if suffix == "/releases?per_page=100&page=1":
                return self.others + ([self.draft] if self.draft else [])
            if suffix == "/git/ref/heads/main":
                return {"ref": "refs/heads/main", "object": {"type": "commit", "sha": self.head}}
            if suffix == f"/git/matching-refs/tags/{tag}":
                return self.refs
            if suffix == "/releases/27":
                return deepcopy(self.draft)
            if suffix == f"/git/ref/tags/{tag}":
                self.assertFalse(self.draft["draft"])
                return {"ref": f"refs/tags/{tag}", "object": {"type": "commit", "sha": self.head}}
        if method == "POST" and suffix == "/releases":
            self.assertIsNone(self.draft)
            self.assertTrue(data["draft"])
            self.assertEqual(self.env["GITHUB_SHA"], data["target_commitish"])
            author = dict(self.publisher, id=33) if self.change_author else dict(self.publisher)
            self.draft = dict(data, id=27, author=author, assets=[])
            return deepcopy(self.draft)
        if method == "POST" and asset:
            self.assertEqual(f"/releases/27/assets?name={asset.name}", suffix)
            self.assertTrue(self.draft["draft"])
            files = self.draft["assets"]
            item = {"name": asset.name, "state": "uploaded", "size": asset.stat().st_size,
                    "id": len(files) + 1, "digest": "sha256:" + sha256(asset)}
            files.append(deepcopy(item))
            if len(files) == 9:
                self.after_upload()
            return item
        if method == "PATCH" and suffix == "/releases/27":
            self.patches.append(data)
            self.draft.update(data, immutable=True)
            if self.ambiguous:
                raise TimeoutError
            return deepcopy(self.draft)
        self.fail((method, path))

    def test_publishes_only_the_complete_approved_new_release(self):
        self.members.extend(collaborator(index, "read") for index in range(200, 305))
        for tag in ("v1.2.3", "v1.2.3-rc.1"):
            with self.subTest(tag=tag):
                self.env["RELEASE_TAG"] = tag
                self.draft = None
                self.patches.clear()
                publish(self.api, self.directory, self.env)
                self.assertEqual([{"draft": False, "make_latest": "false" if "-" in tag else "true"}], self.patches)
                self.assertEqual(payload_names() | {MANIFEST, CHECKSUMS}, {a["name"] for a in self.draft["assets"]})

    def test_rejects_unapproved_writers_including_another_eligible_reviewer_on_page_two(self):
        self.members = [self.custodian, self.writer] + [collaborator(i, "read") for i in range(200, 298)]
        for member in (collaborator(13, "write"), collaborator(33, "maintain"), collaborator(14, "admin"),
                       collaborator(42, "custom"), dict(collaborator(17, "read"), permissions={}),
                       dict(collaborator(17, "read"), permissions=self.writer["permissions"])):
            with self.subTest(member=member):
                self.members.append(member)
                self.reject_before_draft()
                self.members.pop()

    def reject_before_draft(self):
        with self.assertRaises((ValueError, KeyError)):
            publish(self.api, self.directory, self.env)
        self.assertIsNone(self.draft)

    def test_rejects_uncertain_or_unrelated_approval_and_pat_identity(self):
        for target, key, value in (
            (self.env, "GITHUB_RUN_ATTEMPT", "2"), (self.env, "GITHUB_ACTOR_ID", "13"),
            (self.publisher, "id", 12), (self.publisher, "type", "Bot"),
            (self.repository["owner"], "id", 12), (self.repository["owner"], "type", "Organization"),
            (self.repository, "full_name", "some/fork"), (self.rule, "prevent_self_review", False),
            (self.approval, "user", {"id": 99}), (self.approval, "user", {"id": 13}),
            (self.approval, "state", "rejected"), (self.approval, "environments", [{"id": 4, "name": "production"}]),
            (self.writer, "type", "Bot"), (self.reviewers[0], "type", "Team"),
        ):
            with self.subTest(key=key, value=value):
                old, target[key] = target[key], value
                self.reject_before_draft()
                target[key] = old

    def owner_release(self):
        self.env.update(RELEASE_TAG="v0.1.0-rc.1", GITHUB_ACTOR_ID="1456008")
        self.custodian["id"] = self.publisher["id"] = self.repository["owner"]["id"] = 1456008
        self.members = [self.custodian, collaborator(12, "read")]
        self.reviewers[:] = [{"type": "User", "reviewer": {"id": 1456008}}]
        self.approval["user"]["id"] = 1456008
        self.rule["prevent_self_review"] = False

    def test_owner_may_manually_approve_only_the_named_rc(self):
        self.owner_release()
        for tag in ("v0.1.0-rc.2", "v0.1.0-rc.10", "v0.1.0"):
            with self.subTest(tag=tag):
                self.env["RELEASE_TAG"] = tag
                self.reject_before_draft()
        self.env["RELEASE_TAG"] = "v0.1.0-rc.1"
        publish(self.api, self.directory, self.env)
        self.assertTrue(self.draft["immutable"])
        self.assertTrue(self.draft["prerelease"])
        self.assertEqual(1456008, self.draft["author"]["id"])

    def test_owner_rc_requires_the_exact_approval_and_no_other_writer(self):
        self.owner_release()
        for target, key, value in (
            (self.repository, "id", 123), (self.publisher, "id", 12), (self.env, "GITHUB_RUN_ATTEMPT", "2"),
            (self.production, "can_admins_bypass", True), (self.approval, "state", "rejected"),
            (self.approval["user"], "id", 12), (self.approval, "environments", [{"id": 7, "name": "production"}]),
            (self.rule, "reviewers", []), (self.rule, "reviewers", self.reviewers * 2),
            (self.reviewers[0], "type", "Team"), (self.reviewers[0]["reviewer"], "id", 12),
        ):
            with self.subTest(key=key, value=value):
                old, target[key] = target[key], value
                self.reject_before_draft()
                target[key] = old
        self.members.append(collaborator(13, "write"))
        self.reject_before_draft()

    def test_owner_authority_is_rechecked_before_publication(self):
        self.owner_release()
        self.after_upload = lambda: self.publisher.update(id=12)
        with self.assertRaises(ValueError):
            publish(self.api, self.directory, self.env)
        self.assertTrue(self.draft["draft"])
        self.assertEqual([], self.patches)

    def test_rejects_substitute_bundle_at_the_same_commit(self):
        digest = self.bundle(3)
        self.reject_before_draft()
        self.env["CANDIDATE_MANIFEST_SHA256"] = digest
        self.reject_before_draft()

    def test_never_reuses_a_tag_or_a_draft(self):
        self.refs.append({"ref": f"refs/tags/{self.env['RELEASE_TAG']}"})
        self.reject_before_draft()
        self.refs.clear()
        self.others.append({"id": 66, "tag_name": self.env["RELEASE_TAG"]})
        self.reject_before_draft()

    def test_rechecks_authority_target_release_and_assets_after_upload(self):
        for change in (
            lambda: self.members.append(collaborator(13, "write")),
            lambda: self.refs.append({"ref": f"refs/tags/{self.env['RELEASE_TAG']}"}),
            lambda: setattr(self, "head", "2" * 40),
            lambda: self.draft.update(tag_name="v9.9.9"),
            lambda: self.draft.update(id=99),
            lambda: self.draft["author"].update(id=12),
            lambda: self.draft["author"].update(type="Bot"),
            lambda: self.draft["assets"].pop(),
            lambda: self.draft["assets"][0].update(digest="sha256:" + "0" * 64),
            lambda: self.draft["assets"][0].update(id=99),
            lambda: self.draft["assets"].append(deepcopy(self.draft["assets"][0])),
        ):
            with self.subTest(change=change):
                self.draft = None
                self.members = self.members[:3]
                self.refs.clear()
                self.head = self.env["GITHUB_SHA"]
                self.after_upload = change
                with self.assertRaises(ValueError):
                    publish(self.api, self.directory, self.env)
                self.assertIsNotNone(self.draft)
                self.assertEqual([], self.patches)

    def test_wrong_author_never_receives_assets(self):
        self.change_author = True
        with self.assertRaises(ValueError):
            publish(self.api, self.directory, self.env)
        self.assertEqual([], self.draft["assets"])

    def test_ambiguous_publication_is_never_retried_or_deleted(self):
        self.ambiguous = True
        with self.assertRaises(TimeoutError):
            publish(self.api, self.directory, self.env)
        self.assertEqual(1, len(self.patches))
        self.assertFalse(self.draft["draft"])
