"""Check the packaged SDK's Java selection with a local launcher that delegates to the test JDK."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from xml.sax.saxutils import quoteattr
from zipfile import ZipFile

feed, version, work = Path(sys.argv[1]).resolve(), sys.argv[2], Path(sys.argv[3]).resolve()
fixture = work / "feed"
fixture.mkdir(parents=True)
cache = work / "package cache"
marker = work / "launcher"
os.environ.pop("DotKtJavaHome", None)
os.environ.pop("DotKtUseBundledJre", None)
os.environ.update(NUGET_PACKAGES=str(cache), TEST_JAVA=shutil.which("java"), TEST_LAUNCHER=str(marker),
                  JAVA_HOME=str(work / "missing"), DOTNET_CLI_USE_MSBUILD_SERVER="0")
(work / "nuget.config").write_text(f"""<configuration>
  <packageSources><clear/><add key="sdk" value={quoteattr(str(feed))}/>
    <add key="fixture" value={quoteattr(str(fixture))}/></packageSources>
  <fallbackPackageFolders><clear/></fallbackPackageFolders>
</configuration>""")


def dotnet(*args):
    print("dotnet", *args, flush=True)
    result = subprocess.run(["dotnet", *args], cwd=work, stdout=subprocess.PIPE, text=True)
    if result.returncode:
        sys.exit(result.stdout)
    return result.stdout.strip()


new = ("new", "--debug:custom-hive", work / "hive")
dotnet(*new, "install", feed / f"DotKt.Templates.{version}.nupkg")
flag = "--use-bundled-jre"
for template in ("dotkt-cli", "dotkt-mpp"):
    assert flag in dotnet(*new, template, "--help")
    for mode, args in (("default", []), ("disabled", [flag, "false"]), ("enabled", [flag])):
        directory = work / template / mode
        dotnet(*new, template, "-n", "Hello", "-o", directory, *args)
        project = directory / "Hello.csproj"
        assert ("DotKtUseBundledJre" in project.read_text()) == (mode == "enabled")
        if mode == "enabled":
            assert dotnet("msbuild", project, "-getProperty:DotKtUseBundledJre") == "true"

app = work / "dotkt-cli/enabled/Hello.csproj"
# No host package exists yet. Both the disabled setting and an explicit Java home must skip it.
dotnet("restore", app, "-p:DotKtUseBundledJre=false")
wrapper = '#!/bin/sh\necho "$0" > "$TEST_LAUNCHER"\nexec "$TEST_JAVA" "$@"\n'
explicit = work / "Explicit Java"
(explicit / "bin").mkdir(parents=True)
(explicit / "bin/java").write_text(wrapper)
(explicit / "bin/java").chmod(0o755)
dotnet("build", work / "dotkt-mpp/enabled/Hello.csproj", f"-p:DotKtJavaHome={explicit}")
assert Path(marker.read_text().strip()) == explicit / "bin/java"
marker.unlink()

# Check Windows launcher selection without executing Windows binaries.
windows = work / "windows"
(windows / "jre/bin").mkdir(parents=True)
(windows / "jre/bin/java.exe").touch()
assert dotnet("msbuild", app, "-t:DotKtResolveBundledJre", "-p:OS=Windows_NT",
              "-p:NETCoreSdkPortableRuntimeIdentifier=win-x64", f"-p:PkgDotKt_Build_Jre_win-x64={windows}",
              "-getProperty:_DotKtJavaExe") == "java.exe"

# A Windows output RID must still select the Linux build host's private JRE.
cross = ("-p:RuntimeIdentifier=win-x64", "-p:UseAppHost=false", "-p:SelfContained=false")
items = json.loads(dotnet("msbuild", app, *cross, "-getProperty:NETCoreSdkPortableRuntimeIdentifier",
                          "-getItem:PackageReference"))
name = "DotKt.Build.Jre." + items["Properties"]["NETCoreSdkPortableRuntimeIdentifier"]
refs = [ref for ref in items["Items"]["PackageReference"] if ref["Identity"].startswith("DotKt.Build.Jre.")]
expected = dict(Identity=name, Version="[21.*,22.0.0)", IsImplicitlyDefined="true",
                PrivateAssets="all", ExcludeAssets="all", GeneratePathProperty="true")
assert len(refs) == 1 and expected.items() <= refs[0].items(), refs

with ZipFile(fixture / f"{name}.21.0.1.nupkg", "w") as package:
    package.writestr(f"{name}.nuspec", f"""<package><metadata>
<id>{name}</id><version>21.0.1</version><authors>test</authors><description>Test launcher</description>
</metadata></package>""")
    package.writestr("jre/bin/java", wrapper)

dotnet("restore", app, *cross)
launcher = cache / name.lower() / "21.0.1/jre/bin/java"
launcher.chmod(0o444)
output = work / "publish"
dotnet("publish", app, *cross, "-c", "Debug", "--no-restore", "-o", output)
assert Path(marker.read_text().strip()).resolve().is_relative_to(app.parent / "obj")
assert not os.access(launcher, os.X_OK), "the SDK changed the NuGet cache"
assert "dotkt.build.jre" not in (output / "Hello.deps.json").read_text().lower()
assert not any(path.name in ("java", "jre") for path in output.rglob("*"))

dotnet("pack", app, *cross, "-c", "Debug", "--no-build", "-o", output, "-p:PackageVersion=1.0.0")
with ZipFile(output / "Hello.1.0.0.nupkg") as package:
    assert b"dotkt.build.jre" not in package.read("Hello.nuspec").lower()
    assert not any("jre/" in path.lower() for path in package.namelist())
