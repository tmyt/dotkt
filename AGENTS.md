# Project Principles

The compiler pipeline must preserve strict ownership of meaning. Each layer must
operate only on the facts assigned to it and must not infer semantics owned by
another layer.

- `kotc` must project Kotlin IR into BIR using Kotlin vocabulary and semantics.
  It must not decide the CLR representation of those semantics.
- `bir2cir` must resolve Kotlin semantics into their concrete CLR physical
  representation.
- `ilemit` must emit CIR to CIL one-to-one. It must not re-resolve overloads,
  reconstruct Kotlin semantics, or infer the standard-library ABI.
- Stripping method bodies from reference assemblies must not strip declaration
  signatures, generic constraints, or Kotlin metadata.
- The common source layers of the standard library, coroutines, and atomicfu
  must remain aligned with their upstream projects.
- Internal compatibility may be broken deliberately when doing so enables a
  correct design without breaking Kotlin source compatibility.
- The [published binary contract](docs/design-binary-compatibility.md) starts
  with 0.10.0 **stable**. Preserve the operations of unchanged managed clients
  and implementers, including Kotlin-only entries, published metadata and
  executable payloads that a new compiler imports. Retain the reader and
  semantics of every supported profile. Exercise replacements with frozen
  clients, not just a rebuild of both sides.
- Transient BIR/CIR, generated KLIBs and the SDK's private stdlib and links
  are internal. So are artifacts from before the baseline, including 0.10.0
  previews. No compatibility fallback or dedicated diagnostic is required
  for them. Never reconstruct missing facts from names, layout or bodies.
- Fixes must express general rules that produce valid CLR binaries from
  arbitrary Kotlin source. Do not introduce local special cases tied to a
  particular library or function name.

## Design Precedents

- Start with upstream Kotlin for language semantics, common IR lowering,
  and Kotlin Multiplatform design. Use Roslyn as the primary design reference
  for CLR lowering, metadata and IL emission, PDBs, Edit and Continue,
  compiler services, and MSBuild and IDE integration.
- Before designing a new mechanism, examine how the relevant implementation
  divides responsibilities, represents data, and manages its lifetime.
  Follow that design by default while preserving the pipeline boundaries above.
  If a different design is necessary, explain the specific constraint and why
  the precedent does not meet it.

## Declaration Identity

- Resolve names only in the layer responsible for initial selection or where
  an external contract explicitly defines identity by name.
- Once a declaration is selected, preserve its identity through every
  transformation. Never reselect it by name, qualified name, signature, or
  structural similarity.
- Key semantic facts by the declaration they describe, not by its spelling.
  This applies to locals, value and type parameters, members, classifiers,
  and generated declarations. Shadowing must not overwrite another
  declaration's facts.
- If identity is unavailable, fix the producer or the data model where it was
  lost. Do not add a fallback search in the consumer.

# User-Program Undefined Behavior

Project-specific undefined behavior is limited to the cases listed in this
section. Do not infer new undefined behavior from an implementation limitation,
an unsupported feature, or a compiler bug. Except for these cases, Kotlin
source retains Kotlin semantics together with the documented CLR interop and
platform deviations.

- The binding annotations that define the compiler-provided stdlib's CLR
  representation are trusted stdlib/compiler inputs. User-authored use of
  `ClrTypeAlias`, `ClrIntrinsic`, `ClrProperty`, `ClrConv`,
  `ClrRefArgument`, or `ClrArrayFactory` is undefined behavior. The same applies
  to user-authored use of the compiler metadata carriers `ClrExternal`,
  `ClrEventDeclaration`, `ClrAwaitBridge`, and `ClrFlagsOperation`.
  This does not apply to ordinary use of stdlib declarations carrying those
  annotations, nor to the supported user-facing `ClrName` and `ClrField`
  annotations.
- `ClrRef<T>` is compiler vocabulary for a CLR managed reference. Its supported
  user-program forms are passing `byref(x)` directly to a projected CLR
  `ref`/`out` parameter, declaring it as a parameter of a non-suspend Kotlin
  function and accessing that parameter through `.value`, and using
  `var x by byref(refReturningCall())` as the documented live-reference
  delegate. Such a Kotlin parameter is emitted as a real CLR `ref` parameter;
  capturing or storing it is undefined behavior. User-authored return types,
  properties, fields, stored values, or other ordinary uses of `ClrRef<T>`
  remain undefined behavior.
- `StackBuffer<T>` is compiler vocabulary scoped to the literal block of
  `stackBuffer`. The block parameter may be used only through the supported
  stack-buffer operations in that block. It must not be returned, stored,
  captured, passed as an ordinary value, or otherwise escape. A `Span<T>`
  derived from it may be consumed inside the block but must not escape the
  block's dynamic extent. Violating these lifetime rules is undefined
  behavior.
- `ClrEvent<T>` handles read from a projected CLR event or an event implemented
  with `by clrEvent()` may be ordinary parameters, return values, locals, fields,
  stored values, and captured values. Subscription is supported through these
  handles; raising remains supported only through a Kotlin event declaration
  with a synthesized raise accessor. Custom storage and dispatch are supported
  through `ClrEventPolicy<T>` and `by clrEvent(policy)`; subclassing the retained
  `ClrEvent<T>` handle is undefined behavior.

These mechanisms are intentionally not gated on a stdlib or user build mode.
Undefined forms may therefore happen to compile and work. Do not add validation,
diagnostics, build-mode branches, compatibility fallbacks, or special cases
solely to accept or reject them. Do not preserve or deliberately break their
accidental behavior, and do not add fixtures that turn it into a compatibility
requirement. Tests may exercise the supported forms and the compiler-provided
stdlib's use of these mechanisms, but must not assert a particular compiler,
linker, generated-binary, or runtime result for the undefined forms.

# Regression Test Design

- Treat a reproducer as evidence, not a ready-made regression test. Identify
  the contract that failed and what would distinguish correct behavior from
  the regression before choosing a fixture.
- Test each rule at the narrowest layer that owns it and can expose the
  failure. Keep representative end-to-end tests when the risk lies in the
  handoff between layers, packaging, or runtime behavior. Do not mock or
  supply the very fact whose production or preservation is under test.
- Check existing coverage across layers first. Extend an existing test when
  possible. Add another case only for a distinct failure it can detect, not
  simply because a new issue supplied a different reproducer.
- Account for the cumulative cost of the suite, including repeated builds,
  compiler startups, and reference processing. Share compatible setup or
  batch inputs where this preserves isolation and independent assertions.
  Parallelism does not eliminate redundant work.

# Pull Request Workflow

- Follow [the operational runbook](docs/agent-workflow.md) for commands,
  checkpoints, and completion checks. The current user request determines the
  authorized scope; this document does not authorize a milestone loop or release.
- Keep each pull request bounded to its issue. Check the current implementation
  rather than trusting an old diagnosis. Track validated out-of-scope findings
  separately instead of expanding the pull request. Give issues appropriate
  labels and the agreed milestone; do not assign milestones to pull requests.
- Begin each issue in a dedicated Git worktree rather than changing the primary
  working tree.
- While one pull request waits for CI, an independent issue may proceed in its
  own worktree. Normally keep this bounded to one CI-waiting task and one active
  implementation. Keep dependent work ordered; after the base advances, inspect
  relevant changes and integrate them when needed, then validate the new head.
- Open a draft pull request once the focused tests for the changed behavior are
  green. State every outstanding review and validation step in its description.
  Keep the description concise: scope, approach, validation, and pending steps,
  not a growing status diary.
- Run the independent Claude review read-only with network access outside the
  sandbox. Do not impose a short API timeout or force a model override; allow
  20--30 minutes for a long review, and follow the review budget below.
- Mark the draft pull request ready for review only after the independent
  reviews and the complete CI full gate for its final head have succeeded.
  Local focused checks remain required; routinely duplicating the full gate
  with local `make verify` is not required. Keep that command available for
  diagnosis, without treating it as permission to bypass required CI.
  Verify the run's head SHA and every full-gate lane, not just a green subset
  or aggregate hiding skipped jobs; follow the runbook for the lane checklist.
- Investigate CI failures before merge. Do not request, re-request, or wait for
  GitHub Copilot review; it is not a merge condition. Required independent
  reviews and repository checks remain in force.
- Report unavailable required checks and reviewers explicitly. A temporary
  exception requires a current, scoped user decision and never bypasses
  repository protections.
- Validate findings before accepting them. For a finding not adopted, explain
  the evidence in a reply and resolve the thread when authorized.
- When merging is in scope, complete the merge rather than leaving it implicitly
  to the user. Check CI, review disposition, and the final head SHA, and merge
  only that revision through the normal repository rules, without an admin bypass.

# Implementation Review

During implementation, use the narrowest focused checks that exercise the
changed behavior. Once those checks pass and the diff is stable enough to
review, run the independent local reviews in separate processes when their
CLIs are available. Reviews are a fixed budget, not a loop:

- Claude reviews once per pull request iteration: one review of the stable
  diff before handoff. Fixes made in response to findings get focused
  validation and the final gate, not another review round; only substantial
  new work pushed to the same pull request afterwards constitutes a new
  iteration carrying one further Claude review.
- Codex reviews once per semantic milestone of the issue — a design boundary
  such as "the new contract is established", "consumers are switched to the
  new path", "the old path is deleted" — never per diff revision, and never
  for mechanical follow-ups such as comment fixes or one-line corrections.
- The review requirement rides with the gate: a change is reviewed exactly
  when it needs the canonical full gate. A change in the gate-exempt class —
  documentation or comment-only edits to files not executed or consumed by
  the build or gates — is review-exempt as well, and a pull request claiming
  that exemption names it in its description.

This budget is deliberate: unbounded
re-review rounds inflated lead time, and out-of-scope findings folded in
blindly drifted pull requests away from their issue. Do not consider the
change ready for handoff or ready-for-review until the budgeted reviews have
completed, their findings have been validated, and every required final gate
is green on the final diff. A draft pull request may be opened earlier when
its outstanding review and validation status is stated explicitly in the pull
request description.

- Run the reviewers read-only; they must not edit the worktree. Explicitly name
  the artifact each reviewer must inspect: the full staged and unstaged diff
  plus every in-scope untracked file for a dirty worktree (stage intended new
  files first or name them explicitly), or the relevant commit range for
  committed work.
- Give the reviewers the task scope and these project principles, but do not
  pass the implementing agent's conversation context or reasoning. Include all
  known limitations, unresolved questions, and suspected weak points rather
  than only a favorable summary. Run every review from a fresh process with no
  inherited implementation conversation.
- Ask for concrete, evidence-backed findings about correctness, layer ownership,
  generality, binary validity, and missing test coverage, and instruct the
  reviewers to reject weak or speculative hypotheses explicitly.
- For binding or lowering changes, ask: could adding an unrelated declaration
  with the same name change an already selected target or the facts used for it?
- Independently validate every finding before changing the implementation; do
  not apply reviewer suggestions blindly. A validated finding outside the pull
  request's declared scope is reported for the issue tracker, not folded into
  the pull request.
- After addressing material findings, rerun the focused checks — the review
  budget for this iteration is spent, so do not open another review round.
  Push the stable diff and use the complete CI full gate on that final head.
- If the full gate fails, reproduce and iterate with the failing stage or
  focused check locally before pushing the fix; the updated head needs a
  successful full CI gate, not a new review round. Review-only discussion does
  not invalidate a green result. Documentation/comment-only edits to files not
  executed or consumed by the build or gates retain their gate exemption;
  repository-required checks and up-to-date rules still apply.
- If a budgeted review cannot be run, report that explicitly rather than
  silently skipping it.

# Execution State and Cleanup

- Keep one compact current checkpoint with scope, worktree, branch, base/head
  commits, issue/PR, validation results, review budget already spent, live process
  handles, and the next action. On resume, reconcile it with actual Git, GitHub,
  and process state; do not restart completed reviews or old work from history.
- Launch long-running gates and reviews with resumable process handles and
  durable logs. An observation timeout or silence is not process failure or
  completion. Wait on the existing process; do not duplicate it or cut it off
  because a shell observation window expired. Report completion only with its
  exit status and final result.
- After merge, preserve compact validation/review/CI evidence outside the
  disposable worktree, then remove the task's clean worktree and used probes.
  Check for uncommitted and untracked work first. Do not force removal, archive
  whole worktrees, or remove other tasks' files. Report material cleanup and
  whether the removed data is reproducible or preserved.
- A requested release is complete only after the matching tag, publication,
  GitHub Release with the published `.nupkg` files attached as individual assets,
  and isolated public-feed smoke are confirmed. A version bump,
  local package, or successful upload alone is not the release completion proof;
  use the runbook's release checklist.
