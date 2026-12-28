# Application edit origins

Pass `-Xdotkt-edit-origins=<path>` directly to kotc for a development application
compile. Read the sidecar only for a successful invocation. The sidecar is an
internal record for the matching backend, not a shipping BIR, KLIB, or CLR
metadata format. It has no effect on the emitted BIR bytes.

The sidecar separates three kinds of information:

- `birFiles` lists the exact output names and SHA-256 digests of the bytes
  written by the encoder. The consumer must validate the whole batch.
- `documents` lists the normalized source paths and digests of the UTF-8 PSI
  snapshots seen by the compiler. `syntaxSha256` also preserves the parsed
  node kinds, child boundaries, and immutable tokens, but excludes trivia and
  the values of admitted literals. `literals` gives their structural position,
  owner occurrence, kind, and text separately.
- `origins` joins a source occurrence and role to a declaration or carrier
  within this exact BIR batch. `birId` is a `declarationId` or the exact lexical
  local-function ID. `captures` is the complete set of BIR source storage IDs
  explicitly emitted for a capturing closure, not a stable field order. The
  MessagePack writer identifies inline carriers by `(birFile, birOffset)`, the
  address of the carrier map in the uncompressed payload. JSON BIR does not
  supply this kind of edge. The backend, not kotc, records where an actual
  inline splice executes.

A declaration edge is not proof of executable body ownership. kotc checks
the lineage of the original IR constants through plugin transformations;
discarded or duplicated contributions cannot be attributed to a surviving
wrapper. bir2cir tracks body placement separately when lowering creates a
forwarder, moves the code or duplicates it. A changed body must have one
unambiguous implementation in both images to be eligible for this first slice.

Structural positions are meaningful across snapshots only with the same
document paths and syntax digests. A source occurrence can be absent or have
multiple materializations. In particular, the carrier record alone does not
identify a physical method, an unlinked plugin helper, or a stable state field.
Never use a BIR ID, byte address, generated name, or source offset as a
cross-edit match.

This first syntax policy permits changes to existing plain string-template
parts and resolved numeric literals inside ordinary executable bodies. String
escapes and interpolation structure remain fixed. Declarations, default
arguments, field initializers, constructor bodies, and `inline` and `suspend`
function bodies remain fixed. A matching syntax digest is only a source-side
precondition; it does not approve a change in binding, generated code,
captures, declaration layout, or a method without a proven origin.
