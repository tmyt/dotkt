#!/usr/bin/env bash
SCRIPT_NAME="$(basename -- "$0")"
source "$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)/scripts/lib.sh"

FIXTURE="$ROOT/tests/roundtrip/malformed-companion-fixtures/MalformedCompanionFixtures.csproj"
need_tool dll2klib
need_tool bir2cir
DLL2KLIB="$DLL2KLIB_DLL"
BIR2CIR="$BIR2CIR_DLL"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

DOTNET_BIN="$(readlink -f "$(command -v dotnet)")"
DOTNET_REF_PACK="$(dirname "$DOTNET_BIN")/packs/Microsoft.NETCore.App.Ref"
CORE_REF="$(find "$DOTNET_REF_PACK" -path '*/ref/net10.0/System.Runtime.dll' -print | sort -V | tail -1)"
[[ -n "$CORE_REF" ]] || { echo "companion-negative: System.Runtime reference assembly not found" >&2; exit 1; }

BIR="$WORK/probe.bir.json"
printf '%s\n' '{"fileClass":"CompanionNegativeProbeKt","fields":[],"methods":[],"types":[]}' >"$BIR"

run_probe() {
    local tool="$1"
    local dll="$2"
    if [[ "$tool" == "dll2klib" ]]; then
        printf '%s\n' "$dll" >"$WORK/refs.rsp"
        dotnet "$DLL2KLIB" --out "$WORK/klib" "@$WORK/refs.rsp"
    else
        dotnet "$BIR2CIR" "$WORK/cir" --compile-refs "$CORE_REF;$dll" "$BIR"
    fi
}

run_rejected() {
    local tool="$1" dll="$2" expected="$3"
    local log="$WORK/$(basename "$dll").$tool.log"
    if run_probe "$tool" "$dll" >"$log" 2>&1; then
        echo "companion-negative: $tool accepted malformed trusted carrier $dll" >&2
        return 1
    fi
    if ! grep -Eqi "$expected" "$log"; then
        echo "companion-negative: $tool rejected malformed metadata for the wrong reason" >&2
        tail -20 "$log" >&2
        return 1
    fi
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
run_probe dll2klib "$VALID"
run_probe bir2cir "$VALID"
BAD_NAME="$WORK/ValidCompanionCarrier/bin/BadSemanticNameCarrier.dll"
cp "$VALID" "$BAD_NAME"
# Keep the encoded string length unchanged and break only the current T6 name.
LC_ALL=C sed -i 's/\xa4name\xa9Companion/\xa4name\xa9Bad.Name!/g' "$BAD_NAME"
run_rejected dll2klib "$BAD_NAME" 'KotlinTypeMetadata.*invalid semantic owner/name in companion metadata'
run_rejected bir2cir "$BAD_NAME" 'KotlinTypeMetadata.*invalid semantic owner/name in companion metadata'

BAD_LINK="$WORK/ValidCompanionCarrier/bin/UnknownCompanionCarrier.dll"
cp "$VALID" "$BAD_LINK"
# The serialized qualified path is a separate blob from the TypeDef name.
LC_ALL=C sed -i 's/Fixture.Owner+Carrier/Fixture.Owner+Unknown/g' "$BAD_LINK"
run_rejected dll2klib "$BAD_LINK" 'no exact local CompanionInstance link'
run_rejected bir2cir "$BAD_LINK" 'no exact local CompanionInstance link'

for fixture in \
    'WrongOwner:WRONG_COMPANION_OWNER:ordinary nested type of that owner' \
    'MissingLink:MISSING_COMPANION_LINK:no exact local CompanionInstance link' \
    'DuplicateLink:DUPLICATE_COMPANION_LINK:multiple companion claims' \
    'NonPublic:NON_PUBLIC_CARRIER:NestedPublic visibility' \
    'WrongSingleton:WRONG_COMPANION_SINGLETON:self-typed' \
    'GenericNested:GENERIC_OWNER_NESTED_CARRIER:public top-level type'
do
    IFS=: read -r name define expected <<< "$fixture"
    build_fixture "$name" "$define"
    dll="$WORK/$name/bin/$name.dll"
    sed -i 's/XINSTANCE/$INSTANCE/g' "$dll"
    run_rejected dll2klib "$dll" "$expected"
    run_rejected bir2cir "$dll" "$expected"
done

build_fixture NonGenericStaticCarrier NON_GENERIC_STATIC_CARRIER
NON_GENERIC_STATIC="$WORK/NonGenericStaticCarrier/bin/NonGenericStaticCarrier.dll"
run_rejected dll2klib "$NON_GENERIC_STATIC" 'malformed KotlinStaticCarrier'
run_rejected bir2cir "$NON_GENERIC_STATIC" 'malformed trusted.*KotlinStaticCarrier'

build_fixture NonPublicStaticCarrier NON_PUBLIC_STATIC_CARRIER
NON_PUBLIC_STATIC="$WORK/NonPublicStaticCarrier/bin/NonPublicStaticCarrier.dll"
run_rejected dll2klib "$NON_PUBLIC_STATIC" 'KotlinStaticCarrier.*must be public'
run_rejected bir2cir "$NON_PUBLIC_STATIC" 'KotlinStaticCarrier.*must be public'

for fixture in \
    'RichEnumMissingField:RICH_ENUM_MISSING_FIELD:rich enum.*entry field.*MISSING' \
    'RichEnumGenericApi:RICH_ENUM_GENERIC_API:rich enum.*physical API.*missing or ambiguous' \
    'RichEnumMissingApi:RICH_ENUM_MISSING_API:rich enum.*missing EnumRuntimeApi' \
    'RichEnumMissingEntries:RICH_ENUM_MISSING_ENTRIES:rich enum.*EnumRuntimeApi without rich entries'
do
    IFS=: read -r name define expected <<< "$fixture"
    build_fixture "$name" "$define"
    run_rejected dll2klib "$WORK/$name/bin/$name.dll" "$expected"
    run_rejected bir2cir "$WORK/$name/bin/$name.dll" "$expected"
done

if [[ $# == 1 ]]; then
    build_fixture RichEnumOrder RICH_ENUM_ORDER
    run_probe dll2klib "$WORK/RichEnumOrder/bin/RichEnumOrder.dll"
    run_probe bir2cir "$WORK/RichEnumOrder/bin/RichEnumOrder.dll"
    dotnet "$1" --rich-enum-entry-order "$WORK/klib/RichEnumOrder.klib"
fi

build_fixture ExtraStaticCarrierPayload EXTRA_STATIC_CARRIER_PAYLOAD
EXTRA_STATIC_PAYLOAD="$WORK/ExtraStaticCarrierPayload/bin/ExtraStaticCarrierPayload.dll"
run_rejected dll2klib "$EXTRA_STATIC_PAYLOAD" 'KotlinTypeMetadata.*static placement'
run_rejected bir2cir "$EXTRA_STATIC_PAYLOAD" 'KotlinTypeMetadata.*static placement'

build_fixture InstanceStaticCarrierMember INSTANCE_STATIC_CARRIER_MEMBER
INSTANCE_STATIC_MEMBER="$WORK/InstanceStaticCarrierMember/bin/InstanceStaticCarrierMember.dll"
run_rejected dll2klib "$INSTANCE_STATIC_MEMBER" 'contains an instance method or constructor'
run_rejected bir2cir "$INSTANCE_STATIC_MEMBER" 'contains an instance declaration'

build_fixture InstanceCompanionExtensionMethod INSTANCE_COMPANION_EXTENSION_METHOD
INSTANCE_EXTENSION_METHOD="$WORK/InstanceCompanionExtensionMethod/bin/InstanceCompanionExtensionMethod.dll"
run_rejected dll2klib "$INSTANCE_EXTENSION_METHOD" 'KotlinMemberMetadata.*static method'
run_rejected bir2cir "$INSTANCE_EXTENSION_METHOD" 'malformed trusted.*KotlinMemberMetadata.*method'

build_fixture InstanceCompanionExtensionField INSTANCE_COMPANION_EXTENSION_FIELD
INSTANCE_EXTENSION_FIELD="$WORK/InstanceCompanionExtensionField/bin/InstanceCompanionExtensionField.dll"
run_rejected dll2klib "$INSTANCE_EXTENSION_FIELD" 'KotlinMemberMetadata.*static field'
run_rejected bir2cir "$INSTANCE_EXTENSION_FIELD" 'malformed trusted.*KotlinMemberMetadata.*field'

build_fixture WrongTargetCompanionExtension COMPANION_EXTENSION_WRONG_TARGET
WRONG_TARGET_EXTENSION="$WORK/WrongTargetCompanionExtension/bin/WrongTargetCompanionExtension.dll"
run_rejected dll2klib "$WRONG_TARGET_EXTENSION" 'KotlinMemberMetadata.*must annotate.*TypeDefinition'
run_rejected bir2cir "$WRONG_TARGET_EXTENSION" 'KotlinMemberMetadata.*must annotate.*TypeDefinition'

build_fixture WrongPropertyTargetCompanionExtension COMPANION_EXTENSION_PROPERTY_TARGET
WRONG_PROPERTY_TARGET_EXTENSION="$WORK/WrongPropertyTargetCompanionExtension/bin/WrongPropertyTargetCompanionExtension.dll"
run_rejected dll2klib "$WRONG_PROPERTY_TARGET_EXTENSION" 'KotlinMemberMetadata.*must annotate.*PropertyDefinition'
run_rejected bir2cir "$WRONG_PROPERTY_TARGET_EXTENSION" 'KotlinMemberMetadata.*must annotate.*PropertyDefinition'

build_fixture NonFileCompanionExtensionMethod NON_FILE_COMPANION_EXTENSION_METHOD
NON_FILE_EXTENSION_METHOD="$WORK/NonFileCompanionExtensionMethod/bin/NonFileCompanionExtensionMethod.dll"
run_rejected dll2klib "$NON_FILE_EXTENSION_METHOD" 'KotlinMemberMetadata.*static method.*file facade'
run_rejected bir2cir "$NON_FILE_EXTENSION_METHOD" 'malformed trusted.*KotlinMemberMetadata.*method'

build_fixture SpecialNameCompanionExtension SPECIAL_NAME_COMPANION_EXTENSION
SPECIAL_NAME_EXTENSION="$WORK/SpecialNameCompanionExtension/bin/SpecialNameCompanionExtension.dll"
run_rejected dll2klib "$SPECIAL_NAME_EXTENSION" 'KotlinMemberMetadata.*ordinary static method'
run_rejected bir2cir "$SPECIAL_NAME_EXTENSION" 'malformed trusted.*KotlinMemberMetadata.*method'

build_fixture ConstructorCompanionExtension CONSTRUCTOR_COMPANION_EXTENSION
CONSTRUCTOR_EXTENSION="$WORK/ConstructorCompanionExtension/bin/ConstructorCompanionExtension.dll"
run_rejected dll2klib "$CONSTRUCTOR_EXTENSION" 'KotlinMemberMetadata.*invalid companion extension facts'
run_rejected bir2cir "$CONSTRUCTOR_EXTENSION" 'KotlinMemberMetadata.*invalid companion extension facts'

build_fixture StaticConstructorCompanionExtension STATIC_CONSTRUCTOR_COMPANION_EXTENSION
STATIC_CONSTRUCTOR_EXTENSION="$WORK/StaticConstructorCompanionExtension/bin/StaticConstructorCompanionExtension.dll"
run_rejected dll2klib "$STATIC_CONSTRUCTOR_EXTENSION" 'KotlinMemberMetadata.*must annotate.*MethodDefinition'
run_rejected bir2cir "$STATIC_CONSTRUCTOR_EXTENSION" 'KotlinMemberMetadata.*must annotate.*MethodDefinition'

build_fixture NamedArgumentCompanionExtension NAMED_ARGUMENT_COMPANION_EXTENSION
NAMED_ARGUMENT_EXTENSION="$WORK/NamedArgumentCompanionExtension/bin/NamedArgumentCompanionExtension.dll"
run_rejected dll2klib "$NAMED_ARGUMENT_EXTENSION" 'malformed.*KotlinMemberMetadata.*carrier named arguments'
run_rejected bir2cir "$NAMED_ARGUMENT_EXTENSION" 'malformed.*KotlinMemberMetadata.*carrier named arguments'

UNSUPPORTED_TARGET_EXTENSION="$WORK/UnsupportedCompanionExtensionTarget.dll"
dotnet run --project "$ROOT/tests/roundtrip/malformed-companion-fixtures/UnsupportedTargetGenerator.csproj" \
    -v:q -- "$UNSUPPORTED_TARGET_EXTENSION"
run_rejected dll2klib "$UNSUPPORTED_TARGET_EXTENSION" 'KotlinMemberMetadata.*must annotate.*InterfaceImplementation'
run_rejected bir2cir "$UNSUPPORTED_TARGET_EXTENSION" 'KotlinMemberMetadata.*must annotate.*InterfaceImplementation'

UNSUPPORTED_TARGET_STATIC="$WORK/UnsupportedStaticCarrierTarget.dll"
dotnet run --project "$ROOT/tests/roundtrip/malformed-companion-fixtures/UnsupportedTargetGenerator.csproj" \
    -v:q -- "$UNSUPPORTED_TARGET_STATIC" static
run_rejected dll2klib "$UNSUPPORTED_TARGET_STATIC" 'KotlinTypeMetadata.*must annotate.*InterfaceImplementation'
run_rejected bir2cir "$UNSUPPORTED_TARGET_STATIC" 'KotlinTypeMetadata.*must annotate.*InterfaceImplementation'

# A matched constructor on a provably local type must reach the target check.
# A missing/mismatched local definition must fail before that check; a foreign
# lookalike with the same name as a trusted local definition must be ignored.
for variant in type-def module-ref missing wrong-signature foreign-ref missing-site missing-module; do
    dll="$WORK/CarrierCtor-$variant.dll"
    dotnet run --project "$ROOT/tests/roundtrip/malformed-companion-fixtures/UnsupportedTargetGenerator.csproj" \
        -v:q -- "$dll" "$variant"
    for tool in dll2klib bir2cir; do
        case "$variant" in
            type-def|module-ref) run_rejected "$tool" "$dll" 'KotlinTypeMetadata.*must annotate.*InterfaceImplementation' ;;
            missing|wrong-signature) run_rejected "$tool" "$dll" 'KotlinTypeMetadata.*expected one exact local .ctor' ;;
            foreign-ref) run_probe "$tool" "$dll" ;;
            missing-site) run_rejected "$tool" "$dll" 'KotlinBasicEnum.*missing metadata target' ;;
            missing-module) run_rejected "$tool" "$dll" 'KotlinBasicEnum.*missing local ModuleDef' ;;
        esac
    done
done

build_fixture MalformedPrivateCompanionExtension MALFORMED_PRIVATE_COMPANION_EXTENSION
MALFORMED_PRIVATE_EXTENSION="$WORK/MalformedPrivateCompanionExtension/bin/MalformedPrivateCompanionExtension.dll"
run_rejected dll2klib "$MALFORMED_PRIVATE_EXTENSION" 'malformed.*KotlinMemberMetadata.*payload'
run_rejected bir2cir "$MALFORMED_PRIVATE_EXTENSION" 'malformed.*KotlinMemberMetadata.*payload'

build_fixture ParameterizedCompanionExtension PARAMETERIZED_COMPANION_EXTENSION
PARAMETERIZED_EXTENSION="$WORK/ParameterizedCompanionExtension/bin/ParameterizedCompanionExtension.dll"
run_rejected dll2klib "$PARAMETERIZED_EXTENSION" 'KotlinMemberMetadata.*invalid companion extension facts'
run_rejected bir2cir "$PARAMETERIZED_EXTENSION" 'KotlinMemberMetadata.*invalid companion extension facts'

build_fixture DetachedPartialPropertyMember DETACHED_PARTIAL_PROPERTY_MEMBER
DETACHED_PROPERTY="$WORK/DetachedPartialPropertyMember/bin/DetachedPartialPropertyMember.dll"
run_rejected dll2klib "$DETACHED_PROPERTY" 'KotlinMemberMetadata.*without an exact native edge'
run_rejected bir2cir "$DETACHED_PROPERTY" 'KotlinMemberMetadata.*without an exact native edge'

echo "malformed companion/static/rich-enum trusted carriers rejected consistently by dll2klib + bir2cir: OK"
