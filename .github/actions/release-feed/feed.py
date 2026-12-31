"""Stage the project's pinned dependencies for this release runner only."""
import json
import os
from pathlib import Path
import subprocess
from xml.etree import ElementTree as ET


def dependencies(root):
    sdk = json.loads((root / "global.json").read_text())["msbuild-sdks"]["DotKt.Sdk"]
    yield "tmyt/dotkt", f"v{sdk}", sdk, ["DotKt.Sdk", "DotKt.Sdk.Mpp", "DotKt.Toolchain", "DotKt.Stdlib"]
    props = ET.parse(root / "Directory.Build.props")
    for prop, repo, tag_prefix, package in [
        ("DotKtXAtomicFUVersion", "tmyt/dotktx.atomicfu", "v", "DotKtX.AtomicFU"),
        ("DotKtXAtomicFUCompilerVersion", "tmyt/dotktx.atomicfu", "compiler-v", "DotKtX.AtomicFU.Compiler"),
        ("DotKtXCoroutinesVersion", "tmyt/dotktx.coroutines", "v", "DotKtX.Coroutines"),
    ]:
        pin = props.findtext(f"PropertyGroup/{prop}")
        if pin:
            version = pin.strip("[]")
            yield repo, f"{tag_prefix}{version}", version, [package]


def add_feed(config, feed, names):
    tree = ET.parse(config)
    sources = tree.find("packageSources")
    ET.SubElement(sources, "add", key="release-inputs", value=str(feed))
    # The package smoke projects clear inherited sources. Keep their own
    # package mappings intact and route only the upstream pins to this feed.
    mapping = tree.find("packageSourceMapping")
    if mapping is None:
        mapping = ET.SubElement(tree.getroot(), "packageSourceMapping")
        public = ET.SubElement(mapping, "packageSource", key="nuget.org")
        ET.SubElement(public, "package", pattern="*")
    for source in mapping.findall("packageSource"):
        for package in source.findall("package"):
            if package.get("pattern") in names:
                source.remove(package)
    local = ET.SubElement(mapping, "packageSource", key="release-inputs")
    for name in names:
        ET.SubElement(local, "package", pattern=name)
    tree.write(config, encoding="utf-8", xml_declaration=True)


def main():
    feed = Path(os.environ["RUNNER_TEMP"]) / "dotkt-release-inputs"
    feed.mkdir()
    roots = [Path(line) for line in os.environ["PROJECTS"].splitlines() if line]
    names = []
    for repo, tag, version, ids in dependencies(roots[0]):
        patterns = [arg for name in ids for arg in ("--pattern", f"{name}.{version}.nupkg")]
        subprocess.run(["gh", "release", "download", tag, "--repo", repo,
                        "--dir", feed, *patterns], check=True)
        names.extend(ids)
    for root in roots:
        for config in root.rglob("NuGet.config"):
            add_feed(config, feed, names)


if __name__ == "__main__":
    main()
