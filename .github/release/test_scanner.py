"""Exercise scanner pins without downloading or executing tools."""

import hashlib
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from scanner import DIGESTS, install
import test_candidate


class ScannerTests(unittest.TestCase):
    def test_verify_archive_then_executable_before_installation(self):
        with tempfile.TemporaryDirectory() as directory:
            bundle = Path(directory) / "scanner.tar.gz"
            program = Path(directory) / "scanner"
            for name, arch in DIGESTS:
                with self.subTest(name=name, arch=arch):
                    test_candidate.CandidateTests.write_archive(bundle, {name: b"substituted same-version executable"})
                    digest = hashlib.sha256(bundle.read_bytes()).hexdigest()
                    with self.assertRaisesRegex(ValueError, "archive SHA-256"):
                        install(bundle, name, arch, program)
                    with patch.dict(DIGESTS, {(name, arch): (digest, "0" * 64)}):
                        with self.assertRaisesRegex(ValueError, "executable SHA-256"):
                            install(bundle, name, arch, program)
                    self.assertFalse(program.exists())

    def test_installs_only_verified_bytes(self):
        with tempfile.TemporaryDirectory() as directory:
            bundle = Path(directory) / "scanner.tar.gz"
            program = Path(directory) / "scanner"
            test_candidate.CandidateTests.write_archive(bundle, {"grype": b"verified"})
            expected = (hashlib.sha256(bundle.read_bytes()).hexdigest(), hashlib.sha256(b"verified").hexdigest())
            with patch.dict(DIGESTS, {("grype", "arm64"): expected}):
                install(bundle, "grype", "arm64", program)
            self.assertEqual(program.read_bytes(), b"verified")
            self.assertEqual(program.stat().st_mode & 0o777, 0o500)
