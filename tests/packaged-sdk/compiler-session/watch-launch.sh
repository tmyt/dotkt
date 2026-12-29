#!/usr/bin/env bash
# Exercise the real .NET watcher, including the two periods when the Kotlin
# session is absent. Run under the packaged fixture's global.json and feed.
set -euo pipefail
mkdir "$1"
cd "$1"
cat > Console.ktproj <<'EOF'
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <DotKtHotReload>true</DotKtHotReload>
    <RunArguments>one "two words"</RunArguments>
  </PropertyGroup>
  <ItemGroup>
    <None Update="launch.txt" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
EOF
touch launch.txt
cat > Main.kt <<'EOF'
fun main(args: Array<String>) {
    check(args.toList() == listOf("one", "two words"))
    check(System.IO.File.Exists(System.IO.Path.Combine(System.AppContext.BaseDirectory, "launch.txt")))
    println("started:" + System.Environment.ProcessId)
    while (message() == "wait") System.Threading.Thread.Sleep(40)
    println(message() + ":" + System.Environment.ProcessId)
}
fun message() =
EOF

# Keep all logs and intermediate edits out of the set of source files.
save() {
    sed -i "s/^fun message().*/fun message() = \"$1\"/" Main.kt
}
expect() {
    for ((i=0; i<600; i++)); do
        if grep -Eq "$1" ../launch.log; then return; fi
        kill -0 "$watcher" 2>/dev/null || break
        sleep 0.2
    done
    echo "dotnet watch: expected $1" >&2
    tail -35 ../launch.log >&2
    exit 1
}
DOTNET_CLI_UI_LANGUAGE=en-US DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER=1 \
    timeout -k 8s 240s dotnet watch --non-interactive > ../launch.log 2>&1 &
watcher=$!
trap 'kill "$watcher" 2>/dev/null || :; wait "$watcher" 2>/dev/null || :' EXIT

expect 'Fix the error to continue'
save wait
expect '^started:[0-9]+'
pid=$(sed -n 's/^started://p' ../launch.log | head -1)
save live
expect "^live:$pid$"
expect 'Waiting for a file to change before restarting'
test -z "$(find obj/Debug/net10.0/dotkt-watch -name plan.json -print -quit)"
save relaunched
expect '^relaunched:[0-9]+'
test "$(grep -c '^started:' ../launch.log)" = 2
test "$(sed -n 's/^relaunched://p' ../launch.log)" != "$pid"
echo 'dotnet watch: initial error, same-process edit, exit and relaunch: PASS'
