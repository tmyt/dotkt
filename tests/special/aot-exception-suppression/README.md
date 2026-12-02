From the repository root, build and run the focused probe against this checkout:

```sh
make -j4 toolchain stdlib
probe="$PWD/tests/special/aot-exception-suppression"
output="$PWD/build/aot-exception-suppression"
bash scripts/dotkt.sh -o Suppression -d "$output" "$probe/Suppression.kt"
cp build/clr-stdlib-rt/dll/DotKt.Stdlib.dll "$output/"
dotnet run --project "$probe/Host.csproj" -c Release -p:SuppressionProbeDir="$output"
dotnet publish "$probe/Host.csproj" -c Release -r linux-x64 -o "$output/native" \
  -p:SuppressionProbeDir="$output" -p:PublishAot=true
"$output/native/Host"
```

Both runs print `SUPPRESSION_OK`. The C# host must not root collection metadata
on behalf of the application: JIT alone cannot expose trimmed interface members.
