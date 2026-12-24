"""Check the JRE release inputs. Only --publish on the matching tag performs uploads."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
FEED = "https://dotkt.utatane.dev/nuget/index.json"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check_inputs(manifest, directory, commit):
    version = manifest["version"]
    packages = []
    sources = []
    platforms = manifest["platforms"]
    if not platforms:
        raise ValueError("No JRE hosts in the manifest")
    for rid in sorted(platforms):
        name = f"DotKt.Build.Jre.{rid}"
        path = directory / "packages" / f"{name}.{version}.nupkg"
        with ZipFile(path) as package:
            metadata = ElementTree.fromstring(package.read(f"{name}.nuspec")).find("{*}metadata")
            if (metadata.findtext("{*}id") != name or metadata.findtext("{*}version") != version
                    or metadata.find("{*}repository").get("commit") != commit
                    or json.loads(package.read("jre.json")) != manifest):
                raise ValueError(f"Incorrect package identity or provenance for {path}")
        packages.append(path)
    for release in sorted({entry["releaseName"] for entry in platforms.values()}):
        source = manifest["sources"][release]
        path = directory / "sources" / source["archiveName"]
        if path.parent != directory / "sources" or not path.name.endswith(".tar.gz") or digest(path) != source["sha256"]:
            raise ValueError(f"Incorrect source archive for {release}")
        sources.append(path)
    return packages, sources


def check_tag(tag, commit):
    # Resolve the annotated tag again after verification and any environment approval.
    ref = f"refs/tags/{tag}^{{}}"
    remote = subprocess.check_output(["git", "ls-remote", "--tags", "origin", ref], text=True)
    if remote.split() != [commit, ref]:
        raise ValueError(f"Expected annotated tag {tag} pointing at {commit}")


def check_feed(package, version, directory):
    # --skip-duplicate also succeeds for conflicting bytes. Check the actual public V3 content.
    base = "https://dotkt.utatane.dev/nuget/flat"
    name = package.name.removesuffix(f".{version}.nupkg").lower()
    url = f"{base}/{name}/{version}/{package.name.lower()}"
    downloaded = directory / "feed.nupkg"
    subprocess.run(["curl", "-fsSL", "--retry", "5", "--retry-all-errors",
                    "--max-time", "180", "-o", downloaded, url], check=True)
    if digest(downloaded) != digest(package):
        raise ValueError(f"Public feed differs from the release for {package.name}")


def publish(version, commit, packages, sources):
    tag = f"jre-v{version}"
    if os.environ.get("GITHUB_REF") != f"refs/tags/{tag}" or not os.environ.get("NUGET_API_KEY"):
        raise ValueError(f"Publishing requires tag {tag} and NUGET_API_KEY")
    check_tag(tag, commit)
    assets = packages + sources
    # gh creates a draft, attaches the files, then publishes. Never replace an existing release.
    if subprocess.run(["gh", "release", "view", tag], stdout=subprocess.DEVNULL).returncode:
        subprocess.run(["gh", "release", "create", tag, "--verify-tag", "--latest=false",
                        "--title", f"DotKt.Build.Jre {version}",
                        "--notes", "Host JRE packages for kotc and their corresponding Eclipse Temurin sources.",
                        *assets], check=True)

    # A retry after a partial feed push must use the exact bytes attached to the release.
    with tempfile.TemporaryDirectory() as tmp:
        draft = subprocess.check_output(["gh", "release", "view", tag, "--json", "isDraft"], text=True)
        if json.loads(draft)["isDraft"]:
            raise ValueError("Resolve the incomplete draft before publishing to NuGet")
        subprocess.run(["gh", "release", "download", tag, "--dir", tmp], check=True)
        for asset in assets:
            if digest(Path(tmp) / asset.name) != digest(asset):
                raise ValueError(f"Release asset differs from the tested file: {asset.name}")
        check_tag(tag, commit)
        for package in packages:
            # Do not include the API key in a CalledProcessError traceback.
            result = subprocess.run(["dotnet", "nuget", "push", package, "--source", FEED,
                                     "--api-key", os.environ["NUGET_API_KEY"], "--skip-duplicate"])
            if result.returncode:
                raise RuntimeError(f"NuGet push failed for {package.name}")
            check_feed(package, version, Path(tmp))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--publish", action="store_true")
    args = parser.parse_args()
    manifest = json.loads((HERE / "jre.json").read_text())
    version = manifest["version"]
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    packages, sources = check_inputs(manifest, HERE.parents[1] / "build/jre" / version, commit)
    print(f"JRE {version}: {len(packages)} host packages and {len(sources)} source archives verified")
    if args.publish:
        publish(version, commit, packages, sources)


if __name__ == "__main__":
    main()
