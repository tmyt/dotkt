#!/usr/bin/env bash
# Exercise the real .NET watcher, including the periods when the Kotlin
# session is absent, and ordinary launches. Use the packaged fixture's SDK/feed.
set -euo pipefail
mkdir "$1"
cd "$1"
cat > Console.ktproj <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <RunArguments>one "two words"</RunArguments>
  </PropertyGroup>
  <ItemGroup>
    <None Update="launch.txt" CopyToOutputDirectory="PreserveNewest" />
    <KotlinCompile Update="Excluded.kt" Watch="false" />
  </ItemGroup>
  <Target Name="AfterKotlinCompileProbe" />
</Project>
EOF
# Directory.Build.targets is imported after the NuGet toolchain. Both the
# run protocol and a direct IDE query must see its final command.
cat > Directory.Build.targets <<'EOF'
<Project>
  <Target Name="ChooseCustomLauncher" AfterTargets="ComputeRunArguments" Condition="'$(DotKtTestCustomRunCommand)' == 'true'">
    <PropertyGroup>
      <RunCommand>/usr/bin/printf</RunCommand>
      <RunArguments>"custom run command"</RunArguments>
    </PropertyGroup>
  </Target>
</Project>
EOF
touch launch.txt
echo 'fun suffix() = ""' > Excluded.kt
cat > Main.kt <<'EOF'
fun main(args: Array<String>) {
    check(System.IO.File.Exists(System.IO.Path.Combine(System.AppContext.BaseDirectory, "launch.txt")))
    println("arguments:" + args.joinToString("|"))
    println("output:" + System.IO.Path.TrimEndingDirectorySeparator(System.AppContext.BaseDirectory))
    println("started:" + System.Environment.ProcessId)
    while (message() == "wait" && suffix() == "") System.Threading.Thread.Sleep(40)
    println(message() + suffix() + ":" + System.Environment.ProcessId)
}
fun message() =
EOF

# Keep all logs and intermediate edits out of the set of source files.
save() {
    sed -i "s/^fun message().*/fun message() = \"$1\"/" Main.kt
}
expect() {
    for ((i=0; i<600; i++)); do
        if grep -Eq "$1" "$log"; then return; fi
        kill -0 "$watcher" 2>/dev/null || break
        sleep 0.2
    done
    echo "dotnet watch: expected $1" >&2
    tail -35 "$log" >&2
    exit 1
}
start_watch() {
    log=$1
    shift
    DOTNET_CLI_UI_LANGUAGE=en-US DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER=1 \
        timeout -k 8s 240s dotnet watch --non-interactive "$@" > "$log" 2>&1 &
    watcher=$!
}
stop_watch() {
    if [[ -n ${watcher:-} ]]; then
        kill "$watcher" 2>/dev/null || :
        wait "$watcher" 2>/dev/null || :
        watcher=
    fi
}
require_line() {
    if ! grep -Fxq "$2" "$1"; then
        echo "Expected '$2' in $1" >&2
        tail -35 "$1" >&2
        exit 1
    fi
}
trap stop_watch EXIT

start_watch ../launch.log -- "another two words" --literal
expect 'Fix the error to continue'
save wait
expect '^started:[0-9]+'
require_line "$log" 'arguments:one|two words|another two words|--literal'
pid=$(sed -n 's/^started://p' "$log" | head -1)
expect "^watch: ready pid=$pid$"
plan=$(find obj/Debug/net10.0/dotkt-watch -name plan.json -print -quit)
jq -e 'any(.Sources[]; endswith("/Excluded.kt")) and (.WatchSources | length == 1 and (.[0] | endswith("/Main.kt")))' "$plan" >/dev/null
echo 'fun suffix() = "-included"' > Excluded.kt
sleep 2
if grep -q '^watch: applied' "$log"; then echo 'Excluded save started an update.' >&2; exit 1; fi
# A replace-on-save can briefly hide the watched file without changing its contents.
mv Main.kt Main.kt.save
sleep 0.25
mv Main.kt.save Main.kt
sleep 2
if grep -Eq '^(watch: (applied|updates stopped)|wait-included:)' "$log"; then
    echo 'Transient watched-file disappearance triggered an update or stopped the session.' >&2
    tail -35 "$log" >&2
    exit 1
fi
save live
expect "^live-included:$pid$"
expect 'Waiting for a file to change before restarting'
test -z "$(find obj/Debug/net10.0/dotkt-watch -name plan.json -print -quit)"
echo 'fun suffix() = ""' > Excluded.kt
save relaunched
expect '^relaunched:[0-9]+'
test "$(grep -c '^started:' "$log")" = 2
test "$(sed -n 's/^relaunched://p' "$log")" != "$pid"
stop_watch
echo 'dotnet watch: initial error, same-process edit, exit and relaunch: PASS'
dotnet watch --list > ../watch-list.log
require_line ../watch-list.log "$PWD/Main.kt"
if grep -Fq 'Excluded.kt' ../watch-list.log; then echo 'Excluded source in outer watch set.' >&2; exit 1; fi

ordinary_output="output:$(pwd -P)/bin/Debug/net10.0"
if ! timeout -k 8s 120s dotnet run --project Console.ktproj > ../launch-run.log 2>&1; then
    tail -35 ../launch-run.log >&2
    exit 1
fi
require_line ../launch-run.log "$ordinary_output"
require_line ../launch-run.log 'arguments:one|two words'

start_watch ../launch-no-hot-reload.log --no-hot-reload
expect '^relaunched:[0-9]+$'
require_line "$log" "$ordinary_output"
require_line "$log" 'arguments:one|two words'
stop_watch
echo 'dotnet run and dotnet watch --no-hot-reload: ordinary launches: PASS'

# Supply the same run-protocol items as live watch without starting a watcher.
run_with_watch_environment() {
    if ! timeout -k 8s 60s dotnet run --no-build --project Console.ktproj \
        -e DOTNET_WATCH=1 -e DOTNET_MODIFIABLE_ASSEMBLIES=debug > "$1" 2>&1; then
        tail -35 "$1" >&2
        exit 1
    fi
}
if [[ $(uname -s) == Linux ]]; then
    DotKtTestCustomRunCommand=true run_with_watch_environment ../launch-custom.log
    require_line ../launch-custom.log 'custom run command'
    grep -Fq 'DotKt Hot Reload disabled:' ../launch-custom.log
fi
TargetsTriggeredByCompilation=AfterKotlinCompileProbe run_with_watch_environment ../launch-post-compile.log
require_line ../launch-post-compile.log "$ordinary_output"
grep -Fq 'DotKt Hot Reload disabled:' ../launch-post-compile.log
if dotnet msbuild Console.ktproj -getTargetResult:DotKtGetHotReloadLaunch -p:DotKtTestCustomRunCommand=true \
    "-p:DotKtCompilationPlanPath=$PWD/obj/rejected/plan.json" > ../launch-rejected.log 2>&1; then
    echo 'IDE launch bypassed the custom command.' >&2
    exit 1
fi
grep -Fq 'custom RunCommand' ../launch-rejected.log
test ! -e obj/rejected/plan.json
echo 'watch launch eligibility: custom command and post-compilation hook: PASS'
