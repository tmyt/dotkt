"""Inspect carriers through their shared typed codecs in the existing C# inspector."""
import atexit
import json
import os
import subprocess


def slot_payloads(sites, inspector, role="exact"):
    """Read one role (or all roles with None) from selected CIR slots, preserving occurrence identity."""
    attributes = []
    for owner, key, target, *_ in sites:
        matches = [attribute for attribute in owner.get(key, [])
                   if attribute.get("attr", {}).get("name") ==
                   "DotKt.Runtime.CompilerServices.KotlinSlotMetadataAttribute"]
        assert len(matches) <= 1, f"duplicate slot metadata on {target} {owner.get('name')!r}"
        attributes.extend((attribute, target) for attribute in matches)
    if not attributes:
        return {}
    assert all(len(attribute["args"]) == 2 for attribute, _ in attributes), "invalid slot carrier envelope"
    requests = [[attribute["args"][0]["value"], attribute["args"][1]["bytes"], target]
                for attribute, target in attributes]
    result = json.loads(subprocess.check_output([
        "dotnet", inspector, "--decode-slot-carriers",
    ], input=json.dumps(requests), text=True))
    assert len(result) == len(attributes), "typed slot inspection lost a requested occurrence"
    return {id(attribute): payload if role is None else payload[role]
            for (attribute, _), payload in zip(attributes, result) if role is None or role in payload}


def type_payloads(attributes, inspector):
    """Decode the fixture's selected TypeNode leaves in one process, preserving exact attributes."""
    attributes = list(attributes)
    if not attributes:
        return {}
    assert all(len(attribute["args"]) == 2 for attribute in attributes), "invalid TypeNode carrier envelope"
    requests = [[attribute["args"][0]["value"], attribute["args"][1]["bytes"]]
                for attribute in attributes]
    result = json.loads(subprocess.check_output([
        "dotnet", inspector, "--decode-type-carriers",
    ], input=json.dumps(requests), text=True))
    assert len(result) == len(attributes), "typed carrier inspection lost a requested occurrence"
    return {id(attribute): payload for attribute, payload in zip(attributes, result)}


def executable_payload(attribute, inspector):
    codec = attribute["args"][0]["value"]
    assert codec == "bir-msgpack/1", "missing selected executable codec"
    return json.loads(subprocess.check_output([
        "dotnet", inspector, "--decode-carrier", codec, attribute["args"][1]["bytes"],
    ], text=True))

_record_reader = None

def metadata_record(arguments, inspector=None, declaration=None):
    """Read declaration records with the production codec; reuse one inspector per fixture."""
    global _record_reader
    if _record_reader is None:
        _record_reader = subprocess.Popen(
            ["dotnet", inspector or os.environ["METADATA_INSPECTOR_DLL"], "--decode-metadata-lines"],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        def finish():
            _record_reader.stdin.close()
            _record_reader.wait()
        atexit.register(finish)
    request = [arguments[0]["value"], arguments[1]["bytes"]]
    if declaration is not None:
        request.extend((str(len(declaration.get("typeParams", []))), str(declaration.get("name") in (None, ".ctor"))))
    print(json.dumps(request), file=_record_reader.stdin, flush=True)
    return json.loads(_record_reader.stdout.readline())


def metadata_attribute(attribute, owner, inspector=None):
    declaration = owner if attribute["attr"]["name"] == (
        "DotKt.Runtime.CompilerServices.KotlinDeclarationIdentityAttribute"
    ) else None
    return metadata_record(attribute["args"], inspector, declaration)
