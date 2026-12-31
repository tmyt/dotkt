"""Validate the package coordinates and their source before publishing."""
import argparse
import os
from pathlib import Path
import subprocess
from xml.etree import ElementTree
from zipfile import ZipFile


def check_packages(feed, ids, commit, full_version=None):
    packages = {}
    for path in feed.glob("*.nupkg"):
        with ZipFile(path) as package:
            nuspec, = [name for name in package.namelist() if "/" not in name and name.endswith(".nuspec")]
            metadata = ElementTree.fromstring(package.read(nuspec)).find("{*}metadata")
            name = metadata.findtext("{*}id")
            raw = metadata.findtext("{*}version")
            full_version = full_version or raw
            if (name not in ids or raw != full_version or metadata.find("{*}repository").get("commit") != commit
                    or path.name != f"{name}.{raw.split('+')[0]}.nupkg"):
                raise ValueError(f"Package identity or source commit mismatch: {path}")
            packages[name] = path
    if not ids or set(packages) != set(ids):
        raise ValueError(f"Expected {ids} in {feed}, found {list(packages)}")
    for name, path in packages.items():
        print(f"{path.name}: {full_version} from {commit}")
    return full_version, {name: packages[name] for name in ids}


def check_tag(ref, prefix, full_version, commit, require_annotated=False):
    # Some libraries already tag the full version including upstream build metadata.
    version = full_version.split("+")[0]
    if ref not in {f"refs/tags/{prefix}{v}" for v in (version, full_version)}:
        raise ValueError(f"Expected tag {prefix}{full_version} or {prefix}{version}, got {ref}")
    remote = subprocess.check_output(["git", "ls-remote", "--tags", "origin", ref, ref + "^{}"], text=True)
    refs = {name: sha for sha, name in (line.split() for line in remote.splitlines())}
    target = refs.get(ref + "^{}")
    if target is None and not require_annotated:
        target = refs.get(ref)
    if target != commit:
        raise ValueError(f"Expected {ref} pointing to {commit}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=Path("build/nuget-feed"))
    parser.add_argument("--packages", required=True, help="Space-separated package IDs in upload order")
    parser.add_argument("--version", help="Exact nuspec version including build metadata")
    parser.add_argument("--tag-prefix", default="v")
    parser.add_argument("--require-annotated-tag", action="store_true")
    parser.add_argument("--plan", type=Path, help="Check the tag and list packages to publish")
    args = parser.parse_args()
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    raw, packages = check_packages(args.feed, args.packages.split(), commit, args.version)
    if args.plan:
        check_tag(os.environ["GITHUB_REF"], args.tag_prefix, raw, commit, args.require_annotated_tag)
        args.plan.write_text("".join(f"{path}\n" for path in packages.values()))


if __name__ == "__main__":
    main()
