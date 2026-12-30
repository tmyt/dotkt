#!/usr/bin/env python3
"""Calibrate the property/accessor boundary checks independently of the corpus."""
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location(
    "verify_property_accessor_identity", ROOT / "scripts/verify-property-accessor-identity.py"
)
identity = importlib.util.module_from_spec(spec)
spec.loader.exec_module(identity)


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

    def test_cir_property_requires_the_selected_method_definition_slot(self):
        file = Path("fixture.cir.json")
        prop = {"name": "value", "getSlot": 0}
        getter = {"name": "get_value", "localMethodDefinitionSlot": 0}
        self.assertEqual(identity.validate_cir(file, {"properties": [prop], "methods": [getter]}), [])
        namesake = dict(getter, localMethodDefinitionSlot=1)
        errors = identity.validate_cir(file, {"properties": [prop], "methods": [namesake]})
        self.assertEqual(len(errors), 1, errors)
        self.assertIn("getSlot does not name exactly one owning MethodDef", errors[0])


if __name__ == "__main__":
    unittest.main()
