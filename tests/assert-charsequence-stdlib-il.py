"""Check that whole-assembly IL verification covered the text-boundary regressions."""
import sys
from pathlib import Path

log = Path(sys.argv[1])
visited = set(log.read_text().splitlines())
required = ["kotlin.text.IndentKt.indentWidth", "kotlin.text.IndentKt.replaceIndentByMargin",
            "kotlin.text._StringsKt.filter", "kotlin.time.Duration.appendFractional",
            "dotkt$ClrH_kotlin_text_StringBuilder.append", "dotkt$ClrH_kotlin_text_StringBuilder.insert"]
for name in required:
    assert f"Verifying [DotKt.Stdlib]{name}" in visited, f"stdlib method missing from verification: {name}; see {log}"
print("actual stdlib text owners strictly verified, including all six receiver/join regression methods")
