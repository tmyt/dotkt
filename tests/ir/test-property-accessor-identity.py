#!/usr/bin/env python3
"""Calibrate the property/accessor boundary checks independently of the corpus."""
import importlib.util
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))


def load_validator(name):
    spec = importlib.util.spec_from_file_location(name.replace("-", "_"), ROOT / "scripts" / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


identity = load_validator("verify-property-accessor-identity")
schema = load_validator("verify-schema")


class PropertyAccessorIdentityTests(unittest.TestCase):
    def test_source_check_requires_evidence_of_physical_accessor_spelling(self):
        with tempfile.TemporaryDirectory(prefix="dotkt-accessor-scanner-") as temporary:
            root = Path(temporary)
            source = root / "toolchain/bir2cir/Probe.cs"
            source.parent.mkdir(parents=True)
            with patch.object(identity, "ROOT", root):
                source.write_text('var label = methodName[4..];\nvar tail = name.Substring(4);\n')
                self.assertEqual(identity.validate_sources(), [])
                for invalid in ('candidate.StartsWith("get_");', 'var accessor = "set_" + name;'):
                    with self.subTest(invalid=invalid):
                        source.write_text(invalid + "\n")
                        errors = identity.validate_sources()
                        self.assertEqual(len(errors), 1, errors)
                        self.assertIn("physical get_/set_ spelling", errors[0])

    def test_bir_association_requires_the_selected_accessor_declaration(self):
        file = Path("fixture.bir.json")
        prop = {"name": "value", "kotlinAccessors": ["get"], "propertyAssociation": "selected"}
        getter = {"name": "value", "propertyName": "value", "propertyAccessor": "get",
                  "propertyAssociation": "selected"}
        self.assertEqual(identity.validate_bir(file, {"properties": [prop], "methods": [getter]}), [])
        namesake = dict(getter, propertyAssociation="other")
        errors = identity.validate_bir(file, {"properties": [prop], "methods": [namesake]})
        self.assertEqual(len(errors), 1, errors)
        self.assertIn("resolves 0 declaration(s)", errors[0])

    def test_physical_descriptors_are_rejected_in_bir_documents_and_fragments(self):
        for key, value in (("indexParameters", []), ("getSlot", 0), ("setSlot", 0)):
            with self.subTest(key=key):
                root = {"properties": [{key: value}]}
                validator = schema.V()
                validator.walk("fixture.bir.json", root, "")
                self.assertIn(
                    ("fixture.bir.json", "/properties[0]",
                     f"{key} is a bir2cir-authored physical Property descriptor and must not appear in BIR"),
                    validator.viol,
                )
                # Authored fragments go through the identity validator, not the document schema.
                for file in (Path("fixture.bir.json"), Path("fixture.bir-part.json")):
                    self.assertEqual(identity.validate_bir(file, root), [
                        f"{file}:$.properties[0]: bir2cir-only physical Property descriptor leaked into BIR: {key}",
                    ])

    def test_bir_accessor_facts_are_rejected_in_cir_by_both_gates(self):
        file = Path("fixture.cir.json")
        for key, value in (("propertyAssociation", "selected"), ("physicalSlotBridge", True),
                           ("inheritedDefaultAccessors", [])):
            with self.subTest(key=key):
                root = {"methods": [{key: value}]}
                validator = schema.V()
                validator.walk(str(file), root, "")
                self.assertIn(
                    (str(file), "/methods[0]", f"{key} is a BIR property-accessor fact and must be consumed before CIR"),
                    validator.viol,
                )
                self.assertEqual(identity.validate_cir(file, root), [
                    f"{file}:$.methods[0]: BIR-only property identity leaked into CIR: {key}",
                ])

    def test_cir_property_requires_the_selected_method_definition_slot(self):
        file = Path("fixture.cir.json")
        prop = {"name": "value", "getSlot": 0}
        getter = {"name": "get_value", "localMethodDefinitionSlot": 0}
        self.assertEqual(identity.validate_cir(file, {"properties": [prop], "methods": [getter]}), [])
        namesake = dict(getter, localMethodDefinitionSlot=1)
        errors = identity.validate_cir(file, {"properties": [prop], "methods": [namesake]})
        self.assertEqual(len(errors), 1, errors)
        self.assertIn("getSlot does not name exactly one owning MethodDef", errors[0])

    def test_cir_property_field_collision_uses_the_selected_accessor(self):
        file = Path("fixture.cir.json")
        prop = {"name": "value", "getSlot": 0}
        getter = {"name": "get_value", "localMethodDefinitionSlot": 0}
        field = {"name": "value"}
        root = {"properties": [prop], "methods": [getter], "fields": [field]}
        errors = identity.validate_cir(file, root)
        self.assertEqual(len(errors), 1, errors)
        self.assertIn("receiverless CLR Property and field share metadata name", errors[0])
        namesake = dict(getter, localMethodDefinitionSlot=1)
        indexed = dict(root, methods=[namesake, dict(getter, params=[{"name": "index"}])])
        self.assertEqual(identity.validate_cir(file, indexed), [])
        explicit_descriptor = dict(indexed, properties=[dict(prop, indexParameters=[])])
        self.assertEqual(identity.validate_cir(file, explicit_descriptor), [
            f"{file}:$.properties[0]: BIR-only property identity leaked into CIR: indexParameters",
        ])

    def test_cir_keeps_index_operator_markers_but_not_property_accessors(self):
        file = Path("fixture.cir.json")
        for role in ("get", "set"):
            with self.subTest(role=role):
                self.assertEqual(identity.validate_cir(file, {"prop": f"index-{role}"}), [])
                self.assertEqual(identity.validate_cir(file, {"prop": role}), [
                    f"{file}:$: unresolved Kotlin property call reached CIR",
                ])


if __name__ == "__main__":
    unittest.main()
