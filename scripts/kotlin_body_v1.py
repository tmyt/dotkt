"""Bind the published KotlinBody dialect to the current typed graph.

The contract is an input, never a product of generating the internal IR.
A changed internal representation needs an adapter, not a refreshed snapshot.
"""
import json

from bir_lowering_models import base, csharp_type, is_nullable, refkey, wire_fields


def contract(root):
    return json.loads((root / "docs/kotlin-body-v1.json").read_text(encoding="utf-8"))


def type_fields(root, definitions):
    def kind(field):
        if "const" in field:
            return "=" + ("true" if field["const"] is True else field["const"])
        if "enum" in field:
            return "|".join(field["enum"])
        if ref := refkey(field):
            return ref
        if field.get("type") == "array":
            return "[" + kind(field["items"]) + "]"
        return {"string": "string", "integer": "int", "boolean": "bool"}.get(field.get("type"))

    records = {}
    for key, fields in contract(root)["$types"].items():
        shape = definitions[key]
        props = shape["properties"]
        records[key] = set()
        for slot, wire in fields.items():
            name = slot.removesuffix("?")
            if (name not in props or kind(props[name]) != wire or
                    (name in shape["required"]) == slot.endswith("?")):
                raise ValueError(f"KotlinBody V1 needs a type adapter for {key}.{name}")
            records[key].add(name)
        if not records[key].issuperset(shape["required"]):
            raise ValueError(f"KotlinBody V1 needs a type adapter for {key}")
    return records


def bind(root, shapes, definitions, native_keys):
    graph = contract(root)
    del graph["$types"]

    def layout(value):
        field = base(value)
        if codec := field.get("x-dotkt-csharp-codec"):
            return codec
        if csharp_type(field, shapes) == "byte[]":
            return "bytes"
        if field.get("x-dotkt-kotlin-json-type"):
            return "frozen-type"
        if field.get("type") == "array":
            item = field["items"]
            return "[" + layout(item) + ("?" if is_nullable(item) else "") + "]"
        return refkey(field) or csharp_type(field, shapes)

    bindings = {}
    for key, record in graph.items():
        shape = shapes[key]
        model = shape["x-dotkt-model"]
        name = model["name"]
        node = model["domain"] == "birCore"
        props = shape["properties"]
        if record.get("op") != (props["k"]["const"] if node else None):
            raise ValueError(f"KotlinBody V1 needs an operation adapter for {name}")
        available = dict(wire_fields(shapes, name, [(k, v) for k, v in props.items() if k != "k" or not node]))
        for field, expected in record["fields"].items():
            actual = layout(available[field]) if field in available else None
            if actual == "string":
                if field in definitions:
                    actual = "definition"
                elif field in native_keys:
                    actual = "native-key"
            if actual != expected:
                raise ValueError(f"KotlinBody V1 needs an adapter for {name}.{field}: {expected} vs {actual}")
        bindings[name] = record["fields"]
    return bindings
