"""Validate release inputs, and optionally verify the resulting NuGet.org downloads. Never pushes."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
from xml.etree import ElementTree
from zipfile import ZipFile

IDS = ("DotKt.Sdk", "DotKt.Sdk.Mpp", "DotKt.Stdlib", "DotKt.Toolchain", "DotKt.Templates")
BASE = "https://api.nuget.org/v3-flatcontainer"


def check_packages(feed, version, full_version, commit):
    packages = {name: feed / f"{name}.{version}.nupkg" for name in IDS}
    if set(feed.glob("*.nupkg")) != set(packages.values()):
        raise ValueError(f"Expected exactly the five DotKt packages for {version} in {feed}")
    for name, path in packages.items():
        with ZipFile(path) as package:
            metadata = ElementTree.fromstring(package.read(f"{name}.nuspec")).find("{*}metadata")
            if (metadata.findtext("{*}id") != name or metadata.findtext("{*}version") != full_version
                    or metadata.find("{*}repository").get("commit") != commit):
                raise ValueError(f"Package identity or source commit mismatch: {path}")
        print(f"{path.name}: {full_version} from {commit}")
    return packages


def verify_download(original, published):
    # .NET 10 reports the content hash of the unsigned package. Comparing the
    # downloaded ZIP directly would reject the signature added by NuGet.org.
    report = subprocess.check_output(["dotnet", "nuget", "verify", "--all",
                                      "--force-english-output", published], text=True)
    with original.open("rb") as stream:
        expected = base64.b64encode(hashlib.file_digest(stream, "sha512").digest()).decode("ascii")
    lines = {line.strip() for line in report.splitlines()}
    if "Signature type: Repository" not in lines or f"Content hash: {expected}" not in lines:
        raise ValueError(f"Missing repository signature or conflicting public package: {published}")
    print(f"{published.name}: verified repository signature and content hash {expected}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=Path("build/nuget-feed"))
    parser.add_argument("--check-tag", action="store_true")
    parser.add_argument("--download", type=Path, help="Fresh directory for verified GitHub Release assets")
    args = parser.parse_args()
    props = json.loads(subprocess.check_output([
        "dotnet", "msbuild", "packaging/DotKt.Versions.props", "-nologo",
        "-getProperty:DotKtVersionCore,Version"]))["Properties"]
    version = props["DotKtVersionCore"]
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    packages = check_packages(args.feed, version, props["Version"], commit)
    if args.check_tag:
        ref = f"refs/tags/v{version}"
        remote = subprocess.check_output(["git", "ls-remote", "--tags", "origin", ref + "^{}"], text=True)
        if os.environ["GITHUB_REF"] != ref or remote.split() != [commit, ref + "^{}"]:
            raise ValueError(f"Expected annotated {ref} pointing to {commit}")
    if args.download:
        args.download.mkdir(parents=True)
        for name, path in packages.items():
            url = f"{BASE}/{name.lower()}/{version.lower()}/{path.name.lower()}"
            output = args.download / path.name
            # Newly uploaded versions may return 404 while being indexed.
            subprocess.run(["curl", "-fsSL", "--retry", "60", "--retry-all-errors",
                            "--retry-delay", "15", "--retry-max-time", "900", "--max-time", "180",
                            "-o", output, url], check=True)
            verify_download(path, output)


if __name__ == "__main__":
    main()
