#!/usr/bin/env python3
"""Calibrate structural CIR assertions independently of compiler output."""
import json
import pathlib
import subprocess
import unittest

class PatternTests(unittest.TestCase):
    def evaluate(self, actual, expression):
        query = 'include "lowering-pattern"; ' + expression
        result = subprocess.run(['jq', '-L', str(pathlib.Path(__file__).parent), '-e', query],
                                input=json.dumps(actual), text=True, capture_output=True)
        self.assertIn(result.returncode, (0, 1), result.stderr)
        return result.returncode == 0

    def matches(self, actual, pattern):
        return self.evaluate(actual, 'ir_matches(' + json.dumps(pattern) + ')')

    def test_fields_share_an_object_but_not_an_order(self):
        self.assertTrue(self.matches({'value': 7, 'extra': 1, 'k': 'return'}, {'k': 'return', 'value': 7}))
        self.assertFalse(self.matches({'left': {'k': 'return'}, 'right': {'value': 7}}, {'k': 'return', 'value': 7}))

    def test_arrays_retain_order_and_complete_length(self):
        operand = {'kind': 'argument', 'index': 0}
        self.assertTrue(self.matches([1, {'k': 'local', 'operand': operand}], [1, {'operand': operand}]))
        for value in ([2, 1], [1, 2, 3], [1], None):
            self.assertFalse(self.matches(value, [1, 2]))
        self.assertFalse(self.matches([1], []))
        self.assertTrue(self.matches([], []))

    def test_prefix_is_explicit_and_presence_is_not_null(self):
        self.assertTrue(self.matches([1, 2], {'$prefix': [1]}))
        self.assertFalse(self.matches([2, 1], {'$prefix': [1]}))
        self.assertTrue(self.matches({'x': None}, {'x': {'$any': True}}))
        self.assertFalse(self.matches({}, {'x': {'$any': True}}))
        self.assertFalse(self.matches({}, {'x': None}))

    def test_staged_operand_uses_the_selected_local_not_an_argument(self):
        local = {'kind': 'local', 'index': 0}
        argument = {'kind': 'argument', 'index': 0}
        init = {'k': 'const', 'value': {'a': 'i32', 'value': 42}}
        receiver = {'k': 'local', 'operand': local}
        arg = {'k': 'local', 'operand': argument}
        block = {'k': 'valueBlock', 'stmts': [{'k': 'var', 'slot': 0, 'init': init}],
                 'result': {'k': 'callInstance', 'recv': receiver, 'args': [arg]}}
        expected = 'ir_call_operands | .recv == ' + json.dumps(init) + ' and .args == [ir_arg(0)]'
        self.assertTrue(self.evaluate(block, expected))
        block['stmts'].append({'k': 'setLocal', 'operand': argument, 'value': init})
        self.assertTrue(self.evaluate(block, expected))
        block['stmts'].append({'k': 'setLocal', 'operand': local, 'value': init})
        self.assertTrue(self.evaluate(block, 'ir_call_operands | .recv == ir_local(0) and .args == [ir_arg(0)]'))

    def test_receiver_write_precedes_the_staged_argument_read(self):
        staged = {'kind': 'local', 'index': 0}
        original = {'k': 'const', 'value': {'a': 'i32', 'value': 42}}
        updated = {'k': 'const', 'value': {'a': 'i32', 'value': 7}}
        receiver = {'k': 'valueBlock', 'stmts': [{'k': 'setLocal', 'operand': staged, 'value': updated}],
                    'result': {'k': 'local', 'operand': {'kind': 'argument', 'index': 0}}}
        block = {'k': 'valueBlock', 'stmts': [{'k': 'var', 'slot': 0, 'init': original}],
                 'result': {'k': 'callInstance', 'recv': receiver, 'args': [{'k': 'local', 'operand': staged}]}}
        self.assertTrue(self.evaluate(block, 'ir_call_operands | .args == [ir_local(0)]'))

if __name__ == '__main__':
    unittest.main()
