"""Exercise release selection and ordering without credentials or network access."""
import json
import os
from pathlib import Path
import subprocess
import sys
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "packaging/DotKt.Build.Jre"))
import release


class ReleaseTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        manifest = json.loads((release.HERE / "jre.json").read_text())
        version = manifest["version"]
        cls.tag = "jre-v" + version
        commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
        cls.packages, cls.sources = release.check_inputs(manifest, ROOT / "build/jre" / version, commit)
        assert len(cls.packages) == len(manifest["platforms"])
        assert len(cls.sources) == len({p["releaseName"] for p in manifest["platforms"].values()})

    def simulate(self, *, existing=False, corrupt=False, ref=None):
        commands = []
        assets = self.packages + self.sources

        def run(args, **kwargs):
            commands.append(args)
            if args[:3] == ["gh", "release", "view"]:
                return subprocess.CompletedProcess(args, int(not existing))
            if args[:3] == ["gh", "release", "download"]:
                directory = Path(args[-1])
                for asset in assets:
                    (directory / asset.name).symlink_to(asset)
                if corrupt:
                    target = directory / self.sources[-1].name
                    target.unlink()
                    target.write_bytes(b"truncated")
            return subprocess.CompletedProcess(args, 0)

        with patch.dict(os.environ, GITHUB_REF=ref or "refs/tags/" + self.tag, NUGET_API_KEY="dummy"), \
                patch.object(subprocess, "run", run), \
                patch.object(subprocess, "check_output", return_value='{"isDraft": false}'):
            if corrupt or ref:
                with self.assertRaises(ValueError):
                    release.publish(self.tag, self.packages, self.sources)
                self.assertFalse(any(c[0] == "dotnet" for c in commands))
                return
            release.publish(self.tag, self.packages, self.sources)
        creates = [c for c in commands if c[:3] == ["gh", "release", "create"]]
        self.assertEqual(len(creates), int(not existing))
        if creates:
            self.assertEqual(creates[0][-len(assets):], assets)
        pushes = [c for c in commands if c[:3] == ["dotnet", "nuget", "push"]]
        self.assertEqual([c[3] for c in pushes], self.packages)
        self.assertTrue(all(c[5] == "https://dotkt.utatane.dev/nuget/index.json" for c in pushes))
        self.assertEqual(commands[-len(pushes):], pushes)

    def test_release_and_retry(self):
        self.simulate()
        self.simulate(existing=True)

    def test_reject_wrong_ref_or_corrupt_release(self):
        self.simulate(ref="refs/heads/main")
        self.simulate(ref="refs/tags/v1.0.0")
        self.simulate(existing=True, corrupt=True)


if __name__ == "__main__":
    unittest.main()
