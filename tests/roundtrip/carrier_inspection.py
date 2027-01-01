"""Inspect carriers through their shared typed codecs in the existing C# inspector."""
import atexit
import base64
import struct
import json
import os
from pathlib import Path
import subprocess


def slot_payloads(sites, inspector, role="exact", *, documents=()):
    """Read one role (or all roles with None) from selected CIR slots, preserving occurrence identity."""
    attributes = []
    for owner, key, target, *declaring in sites:
        matches = [attribute for attribute in owner.get(key, [])
                   if attribute.get("attr", {}).get("name") ==
                   "DotKt.Runtime.CompilerServices.KotlinDotKtAbiAttribute"]
        assert len(matches) <= 1, f"duplicate slot metadata on {target} {owner.get('name')!r}"
        method = owner if target == "Return" else declaring[0] if declaring else None
        attributes.extend((attribute, target, method, owner) for attribute in matches)
    if not attributes:
        return {}
    keys = {}
    modules = [_prelink(resource, keys)
               for document in documents for resource in document.get("linkedResources", [])
               if resource["name"] == "DotKt.KotlinMetadata"]
    requests = []
    for attribute, target, method, owner in attributes:
        content, = attribute["args"]
        request = [content["bytes"], target]
        if target == "Field":
            request.append(owner.get("definitionKey"))
        elif method is not None:
            records = [value for value in method.get("attrs", [])
                       if value.get("attr", {}).get("name") ==
                       "DotKt.Runtime.CompilerServices.KotlinDotKtAbiAttribute"]
            assert len(records) <= 1, "duplicate declaring identity"
            params = method.get("params", [])
            sequence = 0 if target == "Return" else next(
                index + 1 for index, param in enumerate(params) if param is owner
            )
            declaring_content, = records[0]["args"] if records else (None,)
            request.append([_prelink(declaring_content, keys) if declaring_content is not None else None, len(method.get("typeParams", [])),
                            len(params), sequence, method.get("definitionKey")])
        else:
            request.append(None)
        request.append(owner["ret" if target == "Return" else "type"])
        requests.append(request)
    result = json.loads(subprocess.check_output([
        "dotnet", inspector, "--decode-slot-carriers",
    ], input=json.dumps(dict(slots=requests, modules=modules, keys=keys)), text=True))
    assert len(result) == len(attributes), "typed slot inspection lost a requested occurrence"
    return {id(attribute): payload if role is None else payload[role]
            for (attribute, *_), payload in zip(attributes, result) if role is None or role in payload}


def type_payloads(declarations, inspector=None, facet="representation"):
    """Read a facet of the exact TypeDef record in its physical generic frame."""
    selected = []
    requests = []
    for declaration in declarations:
        matches = [a for a in declaration.get("attrs", []) if a.get("attr", {}).get("name") ==
                   "DotKt.Runtime.CompilerServices.KotlinDotKtAbiAttribute"]
        assert len(matches) <= 1, f"duplicate type metadata on {declaration.get('name')!r}"
        if matches:
            content, = matches[0]["args"]
            arity = len(declaration.get("typeParams", [])) + len(declaration.get("capturedTypeParams", []))
            requests.append([content["bytes"], arity])
            selected.append(id(declaration))
    if not selected:
        return {}
    result = json.loads(subprocess.check_output([
        "dotnet", inspector or os.environ["METADATA_INSPECTOR_DLL"], "--decode-type-carriers",
    ], input=json.dumps(requests), text=True))
    assert len(result) == len(selected), "typed carrier inspection lost a requested occurrence"
    return {owner: payload[facet] for owner, payload in zip(selected, result) if facet in payload}


def member_payloads(owner, inspector=None, *, methods=None):
    """Read composed member facts in the exact declaring physical frame."""
    if methods is None:
        methods = owner.get("methods", [])
    return _member_payloads(((method, owner) for method in methods), inspector)


def member_payloads_in_owners(owners, inspector=None):
    """Batch multiple owners without flattening away each declaring frame."""
    return _member_payloads(((method, owner) for owner in owners for method in owner.get("methods", [])), inspector)


def _prelink(content, keys):
    """Give unlinked CIR operands test tokens, preserving their distinct targets."""
    if not content.get("tokenKeys"):
        return content["bytes"]
    blob = bytearray(base64.b64decode(content["bytes"]))
    for offset, key in zip(content["tokenOffsets"], content["tokenKeys"], strict=True):
        token = 0x06000001 + len(keys)
        keys[f"{0:032x}:{token:08X}"] = key
        struct.pack_into("<I", blob, offset, token)
    return base64.b64encode(blob).decode()


def _member_payloads(sites, inspector):
    keys = {}
    requests, owners = [], []
    prefix = "DotKt.Runtime.CompilerServices."
    for method, owner in sites:
        attributes = method.get("attrs", [])
        members = [a for a in attributes if a["attr"].get("name") == prefix + "KotlinDotKtAbiAttribute"]
        if not members:
            continue
        assert len(members) == 1, f"duplicate member record for {method['name']}"
        content, = members[0]["args"]
        request = [_prelink(content, keys), method["name"], len(method.get("typeParams", []))]
        owner_arity = len(owner.get("capturedTypeParams", [])) + len(owner.get("typeParams", []))
        request.append([len(method.get("params", [])), owner_arity, method.get("static", False)])
        owners.append(id(method))
        requests.append(request)
    if not requests:
        return {}
    results = json.loads(subprocess.check_output(["dotnet", inspector or os.environ["METADATA_INSPECTOR_DLL"],
                                                  "--decode-member-carriers"],
                                                 input=json.dumps(requests), text=True))
    assert len(owners) == len(results)
    for member in results:
        if "projection" in member:
            member["projection"] = keys[member["projection"]]
        if "generatedFrom" in member:
            link = member["generatedFrom"]
            link["source"] = keys[link["source"]]
        origin = member.get("origin", {})
        if origin.get("sourceDeclaration") in keys:
            origin["sourceDeclaration"] = keys[origin["sourceDeclaration"]]
    return dict(zip(owners, results))


def property_accessors(owner, inspector=None):
    """Read projected carrier slots: no native Property or FIR declaration on these methods."""
    assert not owner.get("properties"), owner["name"]
    members = member_payloads(owner, inspector)
    return {id(method): members.get(id(method), {}).get("accessor", {})
            for method in owner.get("methods", [])}


def executable_payload(attribute, inspector, keys=None):
    index, content = attribute["args"]
    assert index["value"] == -1
    return json.loads(subprocess.check_output([
        "dotnet", inspector, "--decode-carrier", _prelink(content, keys if keys is not None else {}),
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
    content, = arguments
    request = [content["bytes"]]
    if declaration is not None:
        request.extend((str(len(declaration.get("typeParams", []))), str(declaration.get("name") in (None, ".ctor"))))
    print(json.dumps(request), file=_record_reader.stdin, flush=True)
    return json.loads(_record_reader.stdout.readline())


def metadata_attribute(attribute, owner, inspector=None):
    return metadata_record(attribute["args"], inspector)


def fixture_contracts(cir_path, assembly, *owners, inspector=None):
    """Verify fixture source types against the actual linked DLL, not raw binding deltas."""
    dll = Path(cir_path).parent.parent / assembly
    return json.loads(subprocess.check_output([
        "dotnet", inspector or os.environ["METADATA_INSPECTOR_DLL"], "--fixture-contracts", dll, *owners]))


def fixture_member_ref(assembly, owner, method, inspector=None):
    """Read the CLR declaration signature (including modifiers) from the actual provider."""
    return json.loads(subprocess.check_output([
        "dotnet", inspector or os.environ["METADATA_INSPECTOR_DLL"], "--fixture-member-ref", assembly, owner, method]))


def fixture_method(cir_path, owner, method):
    dll = Path(cir_path).parent.parent / "RoundtripProducer.dll"
    arity = len(owner.get("typeParams", []))
    name = owner["name"] + (f"`{arity}" if arity else "")
    return subprocess.check_output(["dotnet", os.environ["METADATA_INSPECTOR_DLL"], "--fixture-method",
                                    dll, name, method["name"]], text=True).strip()


def callable_records(method, inspector=None):
    for attribute in method.get("attrs", []):
        if attribute["attr"].get("name") == "DotKt.Runtime.CompilerServices.KotlinDotKtAbiAttribute":
            record = metadata_record(attribute["args"], inspector, method)
            if record is not None:
                record["id"] = method["definitionKey"]
                return [record]
    return []
