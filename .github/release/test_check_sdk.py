"""Exercise the stable SDK floor and latestPatch feature-band boundary."""

import unittest

from check_sdk import supported


class SdkTests(unittest.TestCase):
    def test_accepts_the_patched_sdk_and_later_patches(self):
        self.assertTrue(supported("10.0.405"))
        self.assertTrue(supported("10.0.406"))

    def test_rejects_older_or_unreviewed_sdks(self):
        for version in ("10.0.404", "10.0.399", "10.0.500", "11.0.405", "10.0.406-preview.1", ""):
            with self.subTest(version=version):
                self.assertFalse(supported(version))
