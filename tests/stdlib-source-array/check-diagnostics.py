import re
import sys
from pathlib import Path

output = Path(sys.argv[1]).read_text()
errors = re.findall(r"^.*NegativeProbe\.kt\(\d+,\d+\): error\b(.*)$", output, re.MULTILINE)
expected = {"UPPER_BOUND_VIOLATED", "VALUE_CLASS_CANNOT_EXTEND_CLASSES", "UNSAFE_CALL",
            "NO_RETURN_IN_FUNCTION_WITH_BLOCK_BODY", "RETURN_TYPE_MISMATCH_ON_OVERRIDE"}
assert len(errors) == len(expected), errors
assert {error.partition(": ")[0].strip() for error in errors} == expected, errors
assert output.count("kotc finished: COMPILATION_ERROR") == 1, output
assert "INTERNAL_ERROR" not in output, output
print("source-array diagnostic components reject invalid types, declarations, expressions and control flow: OK")
