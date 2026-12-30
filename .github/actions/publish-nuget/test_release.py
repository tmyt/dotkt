"""Check release tags without credentials or network."""
import unittest
from unittest.mock import patch

import release


class PublishingTests(unittest.TestCase):
    @patch("subprocess.check_output")
    def test_release_tag_and_target(self, remote):
        for ref in ("refs/tags/v1.0.0-rc2", "refs/tags/v1.0.0-rc2+upstream"):
            remote.return_value = f"tag {ref}\ncommit {ref}^{{}}\n"
            release.check_tag(ref, "v", "1.0.0-rc2+upstream", "commit", require_annotated=True)
            with self.assertRaises(ValueError):
                release.check_tag(ref, "v", "1.0.0-rc2+upstream", "moved")
        for prefix in ("v", "compiler-v"):
            ref = f"refs/tags/{prefix}1.0.0"
            remote.return_value = f"commit {ref}\n"
            release.check_tag(ref, prefix, "1.0.0", "commit")
            with self.assertRaises(ValueError):
                release.check_tag(ref, prefix, "1.0.0", "commit", require_annotated=True)
            with self.assertRaises(ValueError):
                release.check_tag(ref, prefix, "1.0.0", "moved")
        for ref in ("refs/heads/v1.0.0", "refs/tags/v1.0.0+other", "refs/tags/v1.0.1"):
            with self.assertRaises(ValueError):
                release.check_tag(ref, "v", "1.0.0", "commit")


if __name__ == "__main__":
    unittest.main()
