"""Exercise tag, immutable duplicate and signature gates without credentials or network."""
import base64
import hashlib
from pathlib import Path
import subprocess
import tempfile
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

    @patch("subprocess.run")
    @patch("subprocess.check_output")
    def test_check_the_whole_batch_before_retrying(self, get, verify):
        with tempfile.TemporaryDirectory() as directory:
            packages = {name: Path(directory) / f"{name}.1.0.0.nupkg" for name in ("First", "Last")}
            last = packages["Last"]
            last.write_bytes(b"original")
            expected = base64.b64encode(hashlib.sha512(last.read_bytes()).digest()).decode()

            def plan(report):
                get.side_effect = ["404", "200"]
                verify.return_value = subprocess.CompletedProcess([], 0, report)
                return release.pending_packages(packages, "1.0.0", ["cert1", "cert2"])

            report = f"Signature type: Repository\nContent hash: {expected}\n"
            self.assertEqual(plan(report), [packages["First"]])
            self.assertIn("--certificate-fingerprint", verify.call_args.args[0])
            for invalid in (report.replace("Repository", "Author"), report.replace(expected, "different")):
                with self.assertRaises(ValueError):
                    plan(invalid)
            get.side_effect = ["404", "503"]
            with self.assertRaises(ValueError):
                release.pending_packages(packages, "1.0.0", ["cert"])
            verify.return_value = subprocess.CompletedProcess([], 1, "invalid signer")
            with self.assertRaisesRegex(ValueError, "invalid signer"):
                release.verify_download(last, last, ["cert"])


if __name__ == "__main__":
    unittest.main()
