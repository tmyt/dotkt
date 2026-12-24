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
        cls.manifest = json.loads((release.HERE / "jre.json").read_text())
        cls.version = cls.manifest["version"]
        cls.tag = "jre-v" + cls.version
        cls.commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
        cls.directory = ROOT / "build/jre" / cls.version
        cls.packages, cls.sources = release.check_inputs(cls.manifest, cls.directory, cls.commit)

    def test_provenance(self):
        hosts = self.manifest["platforms"]
        self.assertEqual(len(self.packages), len(hosts))
        self.assertEqual(len(self.sources), len({p["releaseName"] for p in hosts.values()}))
        with self.assertRaises(ValueError):
            release.check_inputs(self.manifest, self.directory, "wrong-commit")

    def simulate(self, *, existing=False, error=None):
        assets = self.packages + self.sources
        commands, pushes, downloads = [], [], []

        def output(args, **kwargs):
            if args[0] == "git":
                commit = "other" if error == "moved" else self.commit
                return f"{commit}\trefs/tags/{self.tag}^{{}}\n"
            return json.dumps({"isDraft": error == "draft"})

        def run(args, **kwargs):
            commands.append(args)
            if args[:3] == ["gh", "release", "view"]:
                return subprocess.CompletedProcess(args, int(not existing))
            if args[:3] == ["gh", "release", "download"]:
                directory = Path(args[-1])
                for asset in assets:
                    target = directory / asset.name
                    if error == "source" and asset == self.sources[-1]:
                        target.write_bytes(b"truncated")
                    else:
                        target.symlink_to(asset)
            if args[0] == "dotnet":
                self.assertEqual(args[1:3], ["nuget", "push"])
                self.assertEqual(args[5], "https://dotkt.utatane.dev/nuget/index.json")
                pushes.append(args[3])
                if error == "push" and len(pushes) == 2:
                    return subprocess.CompletedProcess(args, 1)
            if args[0] == "curl":
                downloads.append(args[-1])
                target = Path(args[-2])
                target.unlink(missing_ok=True)
                if error == "conflict":
                    target.write_bytes(b"different version contents")
                else:
                    target.symlink_to(pushes[-1])
            return subprocess.CompletedProcess(args, 0)

        ref = "refs/tags/" + self.tag
        if error == "branch":
            ref = "refs/heads/main"
        if error == "main-tag":
            ref = "refs/tags/v1.0.0"
        key = "" if error == "key" else "dummy"
        with patch.dict(os.environ, GITHUB_REF=ref, NUGET_API_KEY=key), \
                patch.object(subprocess, "run", run), patch.object(subprocess, "check_output", output):
            if error:
                with self.assertRaises(RuntimeError if error == "push" else ValueError):
                    release.publish(self.version, self.commit, self.packages, self.sources)
                count = {"push": 2, "conflict": 1}.get(error, 0)
                self.assertEqual(pushes, self.packages[:count])
                if error in ("key", "main-tag", "branch", "moved"):
                    self.assertFalse(commands)
                return
            release.publish(self.version, self.commit, self.packages, self.sources)
        creates = [c for c in commands if c[:3] == ["gh", "release", "create"]]
        self.assertEqual(len(creates), int(not existing))
        if creates:
            self.assertIn("--verify-tag", creates[0])
            self.assertIn("--latest=false", creates[0])
            self.assertEqual(creates[0][-len(assets):], assets)
        self.assertEqual(pushes, self.packages)
        self.assertEqual(downloads, [
            f"https://dotkt.utatane.dev/nuget/flat/dotkt.build.jre.{host}/{self.version}/{package.name.lower()}"
            for host, package in zip(sorted(self.manifest["platforms"]), self.packages)
        ])

    def test_release_and_retry(self):
        self.simulate()
        self.simulate(existing=True)

    def test_fail_closed(self):
        for case in ("branch", "main-tag", "key", "moved", "draft", "source", "push", "conflict"):
            with self.subTest(case=case):
                self.simulate(existing=True, error=case)


if __name__ == "__main__":
    unittest.main()
