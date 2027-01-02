"""Read value flow in CIR assertions without assuming that call operands are inline."""


def signature_value_type(slot):
    """Drop declaration discriminators only when inspecting the value representation."""
    while slot.get("t") == "mod" and slot.get("req") is False:
        marker = slot["m"]
        if marker.get("t") != "fqn" or not marker["name"].startswith("DotKt.Runtime.CompilerServices.$Signature$"):
            break
        slot = slot["of"]
    return slot


def result_value(node):
    while node.get("k") == "valueBlock":
        node = node["result"]
    return node


def objects(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from objects(child)
    elif isinstance(value, list):
        for child in value:
            yield from objects(child)


def kotlin_body(owner, entry):
    """Follow a typed instance facade's selected local MethodDef, never its generated spelling."""
    if entry.get("definitionKey"):
        return entry
    call, = (node for node in objects(entry["body"]) if node.get("k") == "callInstance"
             and node.get("recv") == {"k": "this"} and node.get("ownerType", {}).get("name") == owner["name"])
    target, = (method for method in owner["methods"]
               if method.get("localMethodDefinitionSlot") == call["localMethodDefinitionSlot"])
    assert target.get("definitionKey"), f"facade did not select a declaration: {entry['name']}"
    return target


def operand(body, call, value):
    """Follow an immutable local only in the block whose result is this call."""
    if value.get("k") != "local" or value["operand"]["kind"] != "local":
        return value
    for block in objects(body):
        if block.get("k") != "valueBlock" or block["result"] is not call:
            continue
        selected = value["operand"]
        definitions = [s for s in block["stmts"] if s.get("k") == "var" and s["slot"] == selected["index"]]
        changed = any((n.get("k") == "setLocal" and n["operand"] == selected) or
                      (n.get("k") == "byrefOf" and n.get("inner", {}).get("operand") == selected)
                      for n in objects(block["stmts"]))
        if len(definitions) == 1 and "init" in definitions[0] and not changed:
            return definitions[0]["init"]
    return value
