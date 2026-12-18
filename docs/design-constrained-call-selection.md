# Constrained dispatch: preserve the selected method

Decision for the next lowering migration (#2390). This is not a change to
Kotlin, kotc BIR or the physical CIR schema. A constrained call is a dispatch
form chosen by bir2cir, not a new overload-resolution opportunity.

## Representation

Keep the receiver expression and its address type (`recvType`) on the call.
The applied declaring type (`iface`) belongs to the selected method. For
`T : I<X>` calling `I<X>.pick<Y>`, take the address of the T storage, apply
X to the declaring interface and Y to the selected open method. Substitution
must visit the two applications in their respective frames; it must not edit
the open key, collapse `!0` into `!!0`, or infer X from the result stamp.

Replace the independently writable selectors of the generated lowering
`BirConstrainedCall` with one required choice. Generate the role and its type
walks from the lowering profile of `cirConstrainedCallNode`, not from a new
kotc expression. Reuse existing identities and binding operations:

| Choice | Authority | Permitted transition |
|---|---|---|
| Kotlin | Scoped declaration ID and application, optional native witness | Bind that declaration to a local definition or its published reference. Check any witness against that entry. |
| Native | Scoped open MethodDef key and application | Close that exact definition and retain its reference. |
| Local | Live method definition and application | Allocate the slot once; no consumer-module slot in a portable payload. |
| External | Exact instance MemberRef, including its declaring application | Preserve the reference. Never resolve again by method spelling or signature. |

The method name, argument shapes, stamps and adaptation facts are not
selectors. Copying a call retains its choice; cloning definitions remaps local
links by definition identity. An explicit replacement carries its own choice.
The inverse conversion (`BirInstanceTarget.FromConstrained`) must transfer
the same choice back, including local and external links, without picking a
new declaration from the receiver or discarding a physical witness.
Do not encode a live handle. A portable body must retain the scoped source
choice or exact external reference, never a transient numeric slot.

## Producer cutover

1. In `ConstrainedTypeParameterReceiverBinding.ToConstrained`, transfer the
   selected instance, native-instance or generic-instance target in one
   operation. Resolve inherited edges against the selected declaration path
   before conversion. Realize operation roles (including object slots) at
   their owning pass; do not copy a protocol or a projection as a method key.
   Keep nonvirtual super dispatch separate from constrained virtual dispatch.
2. `ConstrainSourceProperty` transfers the chosen getter or setter, not the
   property name. Keep setter argument order and accessor declaration frames.
3. `NetInteropBinding.BindProjectedInstanceFrame` and the constrained intrinsic
   in `MemberCallSubstitution` use the selected interface key and application.
   Preserve the concrete value receiver separately. Reference receivers
   continue to use their ordinary dispatch path.
4. `SuspendColdLowering.AwaiterCompletionCall` transfers the await slot key
   and takes the address of the stored awaiter. `ProjectedNativeIterator`
   transfers its already bound reference. Neither searches for a method.

Switch these writers and the matching readers together. Narrow
`DeclarationSelectionCustody`, local signature stamping, referenced binding
and `ResolveConstrainedNativeCallSource` to consume their respective cases;
remove optional-key precedence and the independent setters. Project exactly
one local slot or external reference with the matching applied owner. Keep
ilemit's existing address emission, method instantiation and constrained
dispatch. It must not select a declaration or repair the receiver.

## Acceptance

- Exercise local and imported generic interfaces with independently varying
  owner and method arguments, inherited applications and a same-name local
  decoy. Reverse reference order. Check selected IDs, final links, execution
  and ILVerify, not just successful compilation.
- Exercise both property accessors and a mutable value receiver, a stored
  value awaiter and a projected iterator. Check observable mutation (no boxed
  copy) and single evaluation. Retain ordinary reference and super controls.
- Round-trip applicable embedded bodies through both codecs. Missing,
  contradictory or wrongly scoped selections fail even with one plausible
  method. An already linked target cannot be rebound. Verify clone/relocation
  and a second binding pass preserve the same definition.
