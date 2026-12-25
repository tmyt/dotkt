"""Run after make pack. Pass --jre-packages DIR to test a real host package."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.sax.saxutils import escape, quoteattr
from zipfile import ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[2]
FEED = ROOT / "build/nuget-feed"
FLAG = "--use-bundled-jre"
SETTING = "<DotKtUseBundledJre>true</DotKtUseBundledJre>"
WINDOWS = os.name == "nt"


def dotnet(cwd, *args, fail=False, **env):
    print(cwd.name, *args, flush=True)
    result = subprocess.run(["dotnet", *args], cwd=cwd, env={**os.environ, **env},
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, encoding="utf-8")
    if (result.returncode != 0) != fail:
        raise RuntimeError(result.stdout)
    return result.stdout.strip()


def configure(work, *feeds):
    sources = "".join(f'<add key="local{i}" value={quoteattr(str(path))}/>' for i, path in enumerate(feeds))
    (work / "NuGet.Config").write_text(
        f'<configuration><packageSources><clear/>{sources}</packageSources></configuration>')


def isolate(work):
    for key in ("JAVA_HOME", "DotKtJavaHome", "DotKtUseBundledJre"):
        os.environ.pop(key, None)
    os.environ.update(DOTNET_CLI_HOME=str(work), DOTNET_NOLOGO="1", DOTNET_CLI_USE_MSBUILD_SERVER="0",
                      DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_UI_LANGUAGE="en-US")
    # Keep the Gradle launcher's shell utilities, excluding even the macOS java shim.
    tools = work / "tools"
    tools.mkdir()
    if WINDOWS:
        paths = [Path(shutil.which("dotnet")).parent, Path(os.environ["SystemRoot"]) / "System32"]
    else:
        for cmd in "dotnet sh uname ls sed tr xargs chmod".split():
            (tools / cmd).symlink_to(shutil.which(cmd))
        paths = [tools]
    os.environ["PATH"] = os.pathsep.join(map(str, paths))
    assert not shutil.which("java")


def fixture(feed, name, version):
    # Keep the Linux lock portable between test jobs. No Java binaries enter the archive.
    with ZipFile(feed / f"{name}.{version}.nupkg", "w") as package:
        package.writestr(ZipInfo(f"{name}.nuspec"), f"""<package><metadata>
<id>{name}</id><version>{version}</version><authors>test</authors>
<description>Restore probe</description></metadata></package>""")
        package.writestr(ZipInfo("jre/bin/java.exe" if WINDOWS else "jre/bin/java"), "placeholder")


def check_template(work, template, expected, java):
    cache = work / (template + " cache")
    os.environ["NUGET_PACKAGES"] = str(cache)
    configure(work, FEED, JRE_FEED)
    new = ("new", "--debug:custom-hive", work / (template + "-hive"))
    dotnet(work, *new, "install", next(FEED.glob("DotKt.Templates.*.nupkg")))
    assert FLAG in dotnet(work, *new, template, "--help")
    outputs = []
    for mode, options in [("default", []), ("disabled", [FLAG, "false"]), ("enabled", [FLAG])]:
        project = work / template / mode
        dotnet(work, *new, template, "-o", project, "-n", "Hello", *options)
        outputs.append((project / "Hello.csproj").read_text())
    default, disabled, enabled = outputs
    assert "DotKtUseBundledJre" not in default and default == disabled, outputs
    assert SETTING in enabled and enabled.replace(f"    {SETTING}\n", "") == default, outputs

    # Select .NET 10 from the workspace even when the MPP project has its own SDK map.
    settings = json.loads(dotnet(work, "msbuild", project / "Hello.csproj",
                                 "-getProperty:NETCoreSdkPortableRuntimeIdentifier", "-getItem:PackageReference"))
    host = settings["Properties"]["NETCoreSdkPortableRuntimeIdentifier"]
    refs = [item for item in settings["Items"]["PackageReference"]
            if item["Identity"].startswith("DotKt.Build.Jre.")]
    expected_ref = {"Identity": "DotKt.Build.Jre." + host, "Version": "[21.*,22.0.0)", "IsImplicitlyDefined": "true",
                    "PrivateAssets": "all", "ExcludeAssets": "all", "GeneratePathProperty": "true"}
    assert len(refs) == 1 and expected_ref.items() <= refs[0].items(), refs
    dotnet(work, "restore", project)
    package = cache / ("dotkt.build.jre." + host)
    assert list(cache.glob("dotkt.build.jre.*")) == [package]
    home = package / VERSION / "jre"
    if java:
        # Populate only the isolated cache. The compiler must find this copy with no
        # JAVA_HOME, no java on PATH and no access to the original package sources.
        shutil.copytree(java, home, dirs_exist_ok=True, ignore=shutil.ignore_patterns("src.zip", "jmods"))
    assert (home / "release").stat().st_size
    repair = not WINDOWS and template == "dotkt-mpp"
    if repair:
        (home / "bin/java").chmod(0o444)
    configure(work)  # No package source remains available for build or run.
    dotnet(work, "build", project, "--no-restore")
    if repair:
        assert not os.access(home / "bin/java", os.X_OK), "build changed the shared cache"
    assert dotnet(work, "run", "--project", project, "--no-build", "--no-restore") == expected
    print(f"PASS {template} on {host}", flush=True)
    return project, home, host


def check_version(project, host, version):
    assets = json.loads((project / "obj/project.assets.json").read_text())
    jres = [name for name in assets["libraries"] if name.startswith("DotKt.Build.Jre.")]
    assert jres == [f"DotKt.Build.Jre.{host}/{version}"], jres


def restore_project(work):
    project = work / "restore"
    project.mkdir()
    (project / "Probe.csproj").write_text(f"""<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    {SETTING}
  </PropertyGroup>
</Project>""")
    (project / "Probe.kt").touch()
    return project


def check_updates(work, project, host):
    # Resolve these synthetic versions without ever executing their launchers.
    feed = work / "versions"
    feed.mkdir()
    name = "DotKt.Build.Jre." + host
    cache = work / "updates"

    def resolve(version):
        package = cache / name.lower() / version
        if not WINDOWS:
            (package / "jre/bin/java").chmod(0o444)
        props = json.loads(dotnet(project, "msbuild", "-t:DotKtResolveBundledJre",
                                  "-getProperty:_DotKtJreDir,_DotKtJreHome", NUGET_PACKAGES=str(cache)))["Properties"]
        assert Path(props["_DotKtJreDir"]).samefile(package), props
        home = Path(props["_DotKtJreHome"])
        if not WINDOWS:
            assert home.is_relative_to(project) and os.access(home / "bin/java", os.X_OK), props
        return home

    configure(work, FEED, feed)
    for version in ("22.0.0", "21.0.0.1"):
        fixture(feed, name, version)
        if version == "22.0.0":
            error = dotnet(project, "restore", fail=True, NUGET_PACKAGES=str(cache))
            assert "NU1102" in error and name in error, error
    dotnet(project, "restore", NUGET_PACKAGES=str(cache))
    check_version(project, host, "21.0.0.1")
    old_home = resolve("21.0.0.1")
    # Keep the NuGet source list unchanged so the feed change alone cannot invalidate restore.
    shutil.copyfile(JRE_FEED / f"{name}.{VERSION}.nupkg", feed / f"{name}.{VERSION}.nupkg")
    dotnet(project, "restore", "--force-evaluate", NUGET_PACKAGES=str(cache))
    check_version(project, host, VERSION)
    assert resolve(VERSION) != old_home, "reused the previous JRE directory"


def check_lock(work, project, host, linux_lock):
    configure(work, FEED, JRE_FEED)
    lock = project / "packages.lock.json"
    if linux_lock:
        # CI transfers the very same lock from the Linux pack job to all native hosts.
        shutil.copyfile(linux_lock, lock)
        if host == "linux-x64":
            dotnet(project, "restore", "--locked-mode")
        else:
            error = dotnet(project, "restore", "--locked-mode", fail=True)
            assert "NU1004" in error, error
            dotnet(project, "restore")
        check_version(project, host, VERSION)
        deps = json.loads(lock.read_text(encoding="utf-8-sig"))["dependencies"]["net10.0"]
        assert [name for name in deps if name.startswith("DotKt.Build.Jre.")] == ["DotKt.Build.Jre." + host], deps
        lock.unlink()

    (project / "Directory.Build.targets").write_text("""<Project>
  <PropertyGroup>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <NuGetLockFilePath>packages.$(MSBuildProjectName).$(NETCoreSdkPortableRuntimeIdentifier).lock.json</NuGetLockFilePath>
  </PropertyGroup>
</Project>""")
    dotnet(project, "restore")
    assert (project / f"packages.Probe.{host}.lock.json").is_file()
    dotnet(project, "restore", "--locked-mode")
    check_version(project, host, VERSION)


def check_outputs(work, project, host):
    assert "dotkt.build.jre" not in (project / "bin/Debug/net10.0/Hello.deps.json").read_text().lower()
    output = work / "publish"
    dotnet(project, "publish", "--no-restore", "-c", "Debug", "-o", output)
    assert not any(p.name.lower() in ("java", "java.exe", "jre", "libjvm.so", "jvm.dll")
                   for p in output.rglob("*"))
    assert "dotkt.build.jre" not in (output / "Hello.deps.json").read_text().lower()

    configure(work, FEED, JRE_FEED)
    target = "linux-x64" if host.startswith("win-") else "win-x64"
    cross = [f"-p:RuntimeIdentifier={target}", "-p:UseAppHost=false", "-p:SelfContained=false"]
    dotnet(project, "restore", *cross)
    check_version(project, host, VERSION)
    dotnet(project, "build", "--no-restore", *cross)

    library = work / "library"
    dotnet(project, "pack", "-o", library, "-p:OutputType=Library", "-p:PackageVersion=1.0.0")
    with ZipFile(library / "Hello.1.0.0.nupkg") as package:
        assert b"dotkt.build.jre" not in package.read("Hello.nuspec").lower()
        assert not any("jre/" in path.lower() for path in package.namelist())
    consumer = work / "consumer"
    consumer.mkdir()
    (consumer / "App.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Hello" Version="1.0.0" /></ItemGroup>
</Project>""")
    configure(work, FEED, library)
    dotnet(consumer, "restore", NUGET_PACKAGES=str(consumer / "packages"))
    assert "dotkt.build.jre" not in (consumer / "obj/project.assets.json").read_text().lower()


def check_overrides(work, project, home):
    # Move the runtime outside NuGet. Neither the new feed nor the new cache has a JRE.
    java = work / "Explicit Java Home"
    home.rename(java)
    configure(work, FEED)
    cache = work / "plain"
    os.environ["NUGET_PACKAGES"] = str(cache)
    late = work / "Late.csproj"
    late.write_text(f"""<Project>
  <Import Project="Sdk.props" Sdk="DotKt.Sdk" />
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <DotKtUseBundledJre>true</DotKtUseBundledJre>
  </PropertyGroup>
  <Import Project="Sdk.targets" Sdk="DotKt.Sdk" />
  <PropertyGroup><DotKtJavaHome>{escape(str(java))}</DotKtJavaHome></PropertyGroup>
</Project>""")
    dotnet(work, "restore", late)
    (project / "Directory.Build.targets").write_text(
        f"<Project><PropertyGroup><DotKtJavaHome>{escape(str(java))}</DotKtJavaHome></PropertyGroup></Project>")
    dotnet(project, "restore")
    dotnet(project, "build", "--no-restore", "--no-incremental", JAVA_HOME=str(work / "missing"))

    for mode, setting, env in [("default", [], {"JAVA_HOME": str(java)}),
                               ("disabled", ["-p:DotKtUseBundledJre=false"],
                                {"PATH": str(java / "bin") + os.pathsep + os.environ["PATH"]})]:
        plain = project.parent / mode
        dotnet(plain, "restore", *setting)
        error = dotnet(plain, "build", "--no-restore", *setting, fail=True)
        assert "JAVA_HOME" in error, error
        dotnet(plain, "build", "--no-restore", *setting, **env)
    assert not list(cache.glob("dotkt.build.jre.*"))


def main(work, args):
    global JRE_FEED, VERSION
    java = None
    if not args.jre_packages and not args.write_linux_lock:
        java_home = os.environ.get("JAVA_HOME")
        if not java_home:
            raise SystemExit("Set JAVA_HOME to a Java 21 installation or pass --jre-packages DIR.")
        java = Path(java_home).resolve()
        launcher = java / "bin" / ("java.exe" if WINDOWS else "java")
        if not launcher.is_file() or not (java / "release").is_file() or not (java / "lib/modules").is_file():
            raise SystemExit(f"Invalid JAVA_HOME for the test fixture: {java}")
    isolate(work)
    probe = restore_project(work)
    configure(work, FEED)
    host = dotnet(probe, "msbuild", "-getProperty:NETCoreSdkPortableRuntimeIdentifier",
                  NUGET_PACKAGES=str(work / "cache"))
    name = "DotKt.Build.Jre." + host
    if args.jre_packages:
        JRE_FEED = args.jre_packages.resolve()
        (package,) = JRE_FEED.glob(f"{name}.*.nupkg")
        VERSION = package.stem.removeprefix(name + ".")
    else:
        JRE_FEED = work / "fixtures"
        JRE_FEED.mkdir()
        VERSION = "21.0.0.2"
        fixture(JRE_FEED, name, VERSION)
    if args.write_linux_lock:
        configure(work, FEED, JRE_FEED)
        dotnet(probe, "restore", "--use-lock-file", NUGET_PACKAGES=str(work / "cache"))
        check_version(probe, "linux-x64", VERSION)
        shutil.copyfile(probe / "packages.lock.json", args.write_linux_lock)
        return

    check_template(work, "dotkt-mpp", "Hello, World, from a DotKt multiplatform app on .NET!", java)
    project, home, host = check_template(work, "dotkt-cli", "Hello, World, from DotKt — Kotlin on .NET!", java)

    check_updates(work, probe, host)
    check_lock(work, probe, host, args.check_linux_lock)
    print("PASS floating JRE updates and host-specific lock files")
    check_outputs(work, project, host)
    check_overrides(work, project, home)
    print("PASS cross-targeting, publish, pack, downstream restore and Java selection")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--jre-packages", type=Path, help="Directory containing one real package per host")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write-linux-lock", type=Path)
    mode.add_argument("--check-linux-lock", type=Path)
    with tempfile.TemporaryDirectory(prefix="jre-", dir=ROOT / "build") as tmp:
        main(Path(tmp), parser.parse_args())
