"""Run after make pack and packaging/DotKt.Build.Jre/pack.sh <host-rid>."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree
from xml.sax.saxutils import escape, quoteattr
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
FEED = ROOT / "build/nuget-feed"
VERSION = json.loads((ROOT / "packaging/DotKt.Build.Jre/jre.json").read_text())["version"]
JRE_FEED = ROOT / "build/jre" / VERSION / "packages"
FLAG = "--use-bundled-jre"
SETTING = "<DotKtUseBundledJre>true</DotKtUseBundledJre>"
WINDOWS = os.name == "nt"
SDK_PIN = ElementTree.parse(ROOT / "packaging/DotKt.Sdk/Sdk/Sdk.targets").findtext(".//_DotKtJreVersion")


def dotnet(cwd, *args, fail=False, **env):
    # Exercise an independently updated candidate before adoption. The normal path uses
    # the SDK unchanged. Always verify its actual restore item separately below.
    if VERSION != SDK_PIN and args[0] in ("build", "restore", "publish", "pack", "run"):
        args = (*args, f"-p:_DotKtJreVersion={VERSION}")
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


def check_template(work, template, expected):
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
                                 "-getProperty:NETCoreSdkPortableRuntimeIdentifier", "-getItem:PackageDownload"))
    host = settings["Properties"]["NETCoreSdkPortableRuntimeIdentifier"]
    pins = [(d["Identity"], d["Version"]) for d in settings["Items"]["PackageDownload"]
            if d["Identity"].startswith("DotKt.")]
    assert pins == [("DotKt.Build.Jre." + host, f"[{SDK_PIN}]")], pins
    dotnet(work, "restore", project)
    package = cache / ("dotkt.build.jre." + host)
    assert list(cache.glob("dotkt.build.jre.*")) == [package]
    home = package / VERSION / "jre"
    for file in ("NOTICE", "legal/java.base/LICENSE", "release"):
        assert (home / file).stat().st_size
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


def check_outputs(work, project, host):
    output = work / "publish"
    dotnet(project, "publish", "--no-restore", "-c", "Debug", "-o", output)
    assert not any(p.name.lower() in ("java", "java.exe", "jre", "libjvm.so", "jvm.dll")
                   for p in output.rglob("*"))
    assert "dotkt.build.jre" not in (output / "Hello.deps.json").read_text().lower()

    configure(work, FEED, JRE_FEED)
    target = "linux-x64" if host.startswith("win-") else "win-x64"
    cross = [f"-p:RuntimeIdentifier={target}", "-p:UseAppHost=false", "-p:SelfContained=false"]
    dotnet(project, "restore", *cross)
    assets = json.loads((project / "obj/project.assets.json").read_text())
    downloads = assets["project"]["frameworks"]["net10.0"]["downloadDependencies"]
    assert [d["name"] for d in downloads if d["name"].startswith("DotKt.")] == ["DotKt.Build.Jre." + host]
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


def main(work):
    assert SDK_PIN and tuple(map(int, SDK_PIN.split("."))) <= tuple(map(int, VERSION.split(".")))
    isolate(work)
    check_template(work, "dotkt-mpp", "Hello, World, from a DotKt multiplatform app on .NET!")
    project, home, host = check_template(work, "dotkt-cli", "Hello, World, from DotKt — Kotlin on .NET!")

    check_outputs(work, project, host)
    check_overrides(work, project, home)
    print("PASS cross-targeting, publish, pack, downstream restore and Java selection")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="jre-", dir=ROOT / "build") as tmp:
        main(Path(tmp))
