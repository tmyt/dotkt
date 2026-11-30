# Pinned standard-library sources

`run.sh` checks common-source membership and bytes against Kotlin 2.4.21, plus
the separately restored CLR-side sources. It is an offline check: normal
builds and gates do not download Unicode data or consult ICU for full casing.

`unicode-casing-v2.4.21.json` records the generated casing sources from
JetBrains/kotlin revision `9180ce6a7a7d3627f88b424717583f28ddca052d`, directory
`libraries/stdlib/native-wasm/src/generated`, and the Unicode **13.0.0** version
pinned by that revision's `GenerateUnicodeData.kt`. The manifest includes the
existing `_DigitChars.kt` dependency supplying the shared range search.
`check-unicode-casing.py` verifies original byte counts and Git blob identities.
The source headers and upstream license are retained.

To refresh deliberately, run the pinned upstream generator with its declared
UnicodeData, SpecialCasing, PropList, WordBreakProperty and DerivedCoreProperties
inputs, or copy its committed generated outputs. Update the version/revision,
blob identities and focused casing tests together; do not use host-CLR Unicode
tables as replacements. The sole table-source adaptation is the titlecase
fallback calling pinned `uppercaseCharImpl()` instead of CLR-backed public
`uppercaseChar()` (and adding the original file's missing final newline).
The checker reverses exactly that adaptation before checking the upstream blob.

The CLR-specific `UnicodeCaseMappingClr.kt` supplies only surrogate-pair
arithmetic. Public `Char.category` and character classification keep using the
target CLR with the existing explicit category translation. This host data
provider is intentionally distinct from pinned full-casing/context data.
