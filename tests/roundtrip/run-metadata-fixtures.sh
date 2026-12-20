#!/usr/bin/env bash
SCRIPT_NAME="$(basename -- "$0")"
source "$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)/scripts/lib.sh"

FIXTURE="$ROOT/tests/roundtrip/metadata-fixtures/MetadataFixtures.csproj"
need_tool bir2cir
INSPECTOR="${1:?metadata inspector DLL required}"
BIR2CIR="$BIR2CIR_DLL"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

DOTNET_BIN="$(readlink -f "$(command -v dotnet)")"
DOTNET_REF_PACK="$(dirname "$DOTNET_BIN")/packs/Microsoft.NETCore.App.Ref"
CORE_REF="$(find "$DOTNET_REF_PACK" -path '*/ref/net10.0/System.Runtime.dll' -print | sort -V | tail -1)"
[[ -n "$CORE_REF" ]] || { echo "metadata-fixtures: System.Runtime reference assembly not found" >&2; exit 1; }

BIR="$WORK/probe.bir.json"
printf '%s\n' '{"fileClass":"MetadataProbeKt","fields":[],"methods":[],"types":[]}' >"$BIR"

run_probe() {
    dotnet "$BIR2CIR" "$WORK/cir" --compile-refs "$CORE_REF;$1" "$BIR"
}

build_fixture() {
    local name="$1" define="$2" out="$WORK/$1"
    dotnet build "$FIXTURE" -v:q --nologo \
        -p:AssemblyName="$name" \
        -p:DefineConstants="$define" \
        -p:BaseIntermediateOutputPath="$out/obj/" \
        -p:OutputPath="$out/bin/"
}

build_fixture ValidCompanionCarrier ''
VALID="$WORK/ValidCompanionCarrier/bin/ValidCompanionCarrier.dll"
sed -i 's/XINSTANCE/$INSTANCE/g' "$VALID"
run_probe "$VALID"
build_fixture RichEnumOrder RICH_ENUM_ORDER
ordered="$WORK/RichEnumOrder/bin/RichEnumOrder.dll"
run_probe "$ordered"

# Both importers must ignore a foreign attribute with the same name as a local carrier.
foreign="$WORK/ForeignAttribute.dll"
dotnet run --project "$ROOT/tests/roundtrip/metadata-fixtures/ForeignAttribute.csproj" \
    -v:q -- "$foreign"
run_probe "$foreign"
dotnet "$INSPECTOR" --carrier-fixtures "$VALID" "$ordered" "$foreign"
