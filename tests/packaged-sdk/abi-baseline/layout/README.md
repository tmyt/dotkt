# CLR layout check

The packaged ABI fixture compares externally visible sequential and explicit
layouts within a target family and from .NET 8 to .NET 10, without loading
the captured assemblies for execution.
The check includes private instance storage and recursively embedded value
types available in the capture: packing, declared size, sequential field
order or explicit offsets, and the association of visible fields with
storage. Visible fields are identified by name and signature, not name alone.
The same release must expose the same bindings in both images; a later
release may expose previously private storage. Inline-array length
participates in the declared layout. Private field names, metadata rows, and auto-layout internals are
not compared. An in-graph forwarder can satisfy an old layout without
retaining its old implementation location. For cross-family comparisons,
framework type references in signatures use the selected higher consumer's
compile references and follow their forwarders. This affects nominal
identity only; framework definitions do not add layout roots or storage
facts to the capture.

The shipped implementation images of the fixture libraries and stdlib are
compared across cohorts. Within the current distribution, the two fixture
libraries also compare their reference and implementation layouts; the
private stdlib reference image is not used. API compatibility checks handle
missing public entries. This check does not calculate sequential runtime
offsets, expand types outside the capture, or establish custom marshaling,
initialization, or aliasing semantics. For an opaque external generic value
type it conservatively checks its construction and the captured value-type
arguments' storage. It cannot prove that an external type never embeds an
argument. Property-to-backing-field relationships are not inferred from
spelling or IL; only actual field references expose field coordinates.

The fixture's C# client reads and writes an explicit-layout record and
checks its public offsets on the target runtime. Declared size is compared
in metadata, not through the platform marshaler.
