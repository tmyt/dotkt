"""Validate release inputs, and optionally verify the resulting NuGet.org downloads. Never pushes."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile

BASE = "https://api.nuget.org/v3-flatcontainer"
CERTIFICATES = "https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json"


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


def repository_certificates():
    data = json.loads(subprocess.check_output(["curl", "-fsSL", "--max-time", "60", CERTIFICATES]))
    sha256 = "2.16.840.1.101.3.4.2.1"
    certificates = [cert["fingerprints"][sha256] for cert in data["signingCertificates"]]
    if not certificates:
        raise ValueError("No NuGet.org signing certificates")
    return certificates


def verify_download(original, published, certificates):
    # .NET 10 reports the content hash of the unsigned package. Comparing the
    # downloaded ZIP directly would reject the signature added by NuGet.org.
    fingerprints = [arg for cert in certificates for arg in ("--certificate-fingerprint", cert)]
    result = subprocess.run(["dotnet", "nuget", "verify", "--all", "--force-english-output", *fingerprints, published],
                            stdout=subprocess.PIPE, text=True)
    if result.returncode:
        raise ValueError(f"NuGet verification failed for {published.name}:\n{result.stdout}")
    with original.open("rb") as stream:
        expected = base64.b64encode(hashlib.file_digest(stream, "sha512").digest()).decode("ascii")
    lines = [line.strip() for line in result.stdout.splitlines()]
    signatures = [line for line in lines if line.startswith("Signature type:")]
    if signatures != ["Signature type: Repository"] or f"Content hash: {expected}" not in lines:
        raise ValueError(f"Missing repository signature or conflicting public package: {published}")
    print(f"{published.name}: verified repository signature and content hash {expected}")


def public_url(name, version, path):
    return f"{BASE}/{name.lower()}/{version.lower()}/{path.name.lower()}"


def pending_packages(packages, version, certificates):
    # A failed run may have published a subset. Check *all* existing packages
    # before sending another one. Never treat a transport error as a missing ID.
    pending = []
    with tempfile.TemporaryDirectory() as directory:
        for name, path in packages.items():
            output = Path(directory) / path.name
            status = subprocess.check_output([
                "curl", "-sSL", "--max-time", "180", "-w", "%{http_code}", "-o", output,
                public_url(name, version, path)], text=True)
            if status == "404":
                pending.append(path)
            elif status == "200":
                verify_download(path, output, certificates)
            else:
                raise ValueError(f"Cannot check {path.name} on NuGet.org: HTTP {status}")
    return pending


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
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--plan", type=Path, help="Check public versions and tag, then list only missing packages")
    mode.add_argument("--download", type=Path, help="Fresh directory for verified GitHub Release assets")
    args = parser.parse_args()
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    raw, packages = check_packages(args.feed, args.packages.split(), commit, args.version)
    version = raw.split("+")[0]
    if args.plan:
        pending = pending_packages(packages, version, repository_certificates())
        check_tag(os.environ["GITHUB_REF"], args.tag_prefix, raw, commit, args.require_annotated_tag)
        args.plan.write_text("".join(f"{path}\n" for path in pending))
    if args.download:
        certificates = repository_certificates()
        args.download.mkdir(parents=True)
        for name, path in packages.items():
            url = public_url(name, version, path)
            output = args.download / path.name
            # Newly uploaded versions may return 404 while being indexed.
            subprocess.run(["curl", "-fsSL", "--retry", "60", "--retry-all-errors",
                            "--retry-delay", "15", "--retry-max-time", "900", "--max-time", "180",
                            "-o", output, url], check=True)
            verify_download(path, output, certificates)


if __name__ == "__main__":
    main()
