@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package kotc.backend

import kotc.bir.TypeNode
import kotc.bir.BirBindingReference
import kotc.bir.BirExpression
import kotc.bir.BirCallBinding
import kotc.bir.BirCallEvaluation
import org.jetbrains.kotlin.ir.declarations.IrTypeParameter
import org.jetbrains.kotlin.ir.expressions.IrExpression
import org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.IrTypeArgument
import org.jetbrains.kotlin.ir.types.IrTypeProjection
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.types.impl.IrCapturedType
import org.jetbrains.kotlin.ir.types.impl.buildSimpleType
import org.jetbrains.kotlin.ir.types.impl.makeTypeProjection

// A default's source types close into its caller's frame. Parameters obtained from that caller retain the
// frame of their own bounds; the callee substitution must not be applied to those bounds a second time.
// A declaration authored inside the default instead has bounds in the current source frame.
internal class DefaultTypeFrame(
	val values: ((IrType) -> IrType)? = null,
	val arguments: ((IrType) -> IrType?)? = null,
	val callerBounds: Map<IrTypeParameter, DefaultTypeFrame> = emptyMap(),
	// Only the explicit IR tree is closed. A lifted classifier's implicit arguments
	// come from its declaration and still need the original use-site substitution.
	val implicitArguments: DefaultTypeFrame? = null,
) {
	fun boundsFrame(parameter: IrTypeParameter): DefaultTypeFrame = callerBounds[parameter] ?: this
	val closed: DefaultTypeFrame = if (values == null) this else DefaultTypeFrame(callerBounds = callerBounds, implicitArguments = this)
}

internal inline fun <T> BirEmitter.withDefaultTypeFrame(frame: DefaultTypeFrame, emit: () -> T): T {
	val saved = defaultTypeFrame
	defaultTypeFrame = frame
	return try { emit() } finally { defaultTypeFrame = saved }
}

// THE CALL-EVALUATION PLAN (BIR `callEval` / `bindRef`; spec docs/bir-cir-spec.md §2.7).
//
// A Kotlin call evaluates its receiver, then each supplied argument, then the callee's omitted defaults — each
// EXACTLY ONCE, whatever number of emitted positions ends up reading it. On the CLR those readers are not one
// position: a filled default splices an earlier value,
// a cross-module `@KotlinDefault` carrier binds `{this}`/`{defaultArgParam n}` to the call's own values. Rendering
// the expression again per reader evaluates it again; hoisting some readers into temps and not others reorders it.
//
// The plan removes the choice. kotc emits ONE ordered list of BINDINGS — the semantic values this call supplies, in
// Kotlin evaluation order — and every reader (the call's own slot or a spliced default) is a
// `bindRef`, a pure READ that may be cloned freely because cloning a read is not cloning an evaluation. bir2cir's
// CallEvalLowering then decides the physical form ONCE, after every splice has run, and SuspendColdLowering decides
// the storage ONCE, from liveness. No layer may "decline to bind" and fall back to duplicating an expression.
//
// GRANULARITY — no single predicate decides this; a scope and the decision to BIND inside it compose. A plan SCOPE
// is installed around EVERY call ([expr] via [withCallPlan], plus the declaration-position call sites that install
// their own), but an empty scope costs nothing: an expression-position call unwraps through [CallPlan.wrap], which
// emits a `callEval` only when the plan actually bound something and returns the bare call otherwise, and the
// declaration-position sites drop their bindings on `isEmpty` the same way.
// What BINDS inside the scope is two independent things:
//  - the `planNeeded` test in [filledArgs] / [filledExternalArgs] (BirEmitterCalls.kt), whose triggers are
//    enumerated at those two sites — a same-module default that READS one of the call's values (§2.7 trigger (a)),
//    a cross-module omission (trigger (b)), and a fill sitting before a slot the call supplies (trigger (c));
//  - a `callInline` (trigger (d), BirEmitterInline.kt), which binds UNCONDITIONALLY: a spliced body may read a
//    supplied value any number of times, so every value such a call supplies has a second reader by construction.
//    A call that supplies none — the lambda-only `run { … }` — still binds nothing and emits no plan.
// So a plan is emitted only where a value can acquire a SECOND reader, or where the positional array's ORDER is not
// Kotlin's. Without one the positional argument array IS the evaluation plan: one reader per value, positional
// order = Kotlin order. The standing invariant is the converse: any transform that gives a call value a second
// consumer must go through a plan.

/** One call site's ordered evaluation plan, built while its arguments are rendered. Installed for the call node by
 *  [BirEmitter.withCallPlan] and read back by [filledArgs] / [filledExternalArgs]. */
internal class CallPlan(private val e: BirEmitter) {
	private val bindings = ArrayList<BirCallBinding>()
	private val registered = ArrayList<IrExpression>()

	val isEmpty: Boolean get() = bindings.isEmpty()

	/** Append a binding for an ALREADY-RENDERED expression and return the `bindRef` that reads it.
	 *  `phase` is `recv`/`arg`/`default` (documentation of where the value comes from, and what the ordering rule
	 *  below means); `kind` is `value` or `address`; `role` is the source-level phrase a storage diagnostic uses
	 *  instead of the minted id. Append order IS Kotlin evaluation order — the caller is responsible for calling
	 *  this in that order, which is why [filledArgs] renders every supplied value before any filled default. */
	fun bind(phase: String, kind: String, stable: Boolean, type: TypeNode, role: String, expr: BirExpression): BirBindingReference {
		// `dotkt$b…` NAMESPACE, minted from `scopeCounter` — the counter the emitter's other call-site synthesis uses,
		// distinct from `localSlotCounter` (which renames ordinary locals to `dotkt$localN`) and from `inlCounter`
		// (the `__…` frame names). The three prefixes are disjoint by construction, so no counter has to know the
		// others exist, and `$` is not writable in a plain Kotlin identifier, so a user name cannot alias any of them.
		// This id is the plan's own key, not a local name: bir2cir mints the local a binding lowers to (spec §2.7).
		val id = "dotkt\$b${e.scopeCounter++}"
		bindings.add(BirCallBinding(id, phase, kind, stable, type, role, expr))
		return BirBindingReference(id, type)
	}

	/** Bind an IR value of this call and register the binding as THE rendering of that IR node, so every other reader
	 *  — the call's own receiver/argument slot, an inner-class `new`'s enclosing-instance argument, a spliced default —
	 *  reaches it through the ordinary `expr()` and renders the same read. Re-binding the same node is a no-op. */
	fun bindValue(node: IrExpression, phase: String, role: String): BirExpression {
		e.planReads[node]?.let { return it }
		// `expr(node)` FIRST: it may itself install a nested plan, whose bindings belong to that inner call.
		val rendered = e.expr(node)
		// A reordered argument may already read a binding of this very plan. Its formal slot and
		// default readers must read the original binding directly, not a second, apparently stable alias.
		val ref = if (rendered is BirBindingReference && bindings.any { it.id == rendered.id }) rendered
			else bind(phase, "value", e.isStableValue(node), e.birType(node.type), role, rendered)
		e.planReads[node] = ref
		registered.add(node)
		return ref
	}

	/** Drop the node registrations when the plan's scope ends (a nested emission of the same IR node elsewhere is a
	 *  different call site's value). */
	fun release() {
		registered.forEach { e.planReads.remove(it) }
	}

	fun bindingFacts(): List<BirCallBinding> = bindings.toList()

	/** The call node under its plan — or the bare call when nothing was bound (no plan is emitted then: the positional
	 *  array already IS the evaluation plan). */
	fun wrap(call: BirExpression, type: TypeNode): BirExpression =
		if (bindings.isEmpty()) call
		else BirCallEvaluation(type, bindingFacts(), call, e.activeSemanticOwner ?: e.fileClass)
}

/** Run `emit` with a fresh evaluation plan installed for `call`, hand back both. The plan is scoped: a nested call
 *  emitted inside `emit` installs its own, and the node registrations are released on the way out. */
internal fun <T> BirEmitter.withCallPlan(call: IrExpression, emit: () -> T): Pair<CallPlan, T> {
	val plan = CallPlan(this)
	val previous = callPlans.put(call, plan)
	val out = try { emit() } finally {
		plan.release()
		if (previous != null) callPlans[call] = previous else callPlans.remove(call)
	}
	return plan to out
}

// Kotlin's substitutor walks the entire type, asking each simple type for its classifier.
// A capture has none. Expose the original projection before substituting inside it,
// just as birTypeProjection does when rendering a type outside a default.
internal fun IrType.withSourceProjections(): IrType {
	// A standalone capture is read through its upper bound. A dependent
	// bound can itself be captured, or contain further projected arguments.
	if (this is IrCapturedType) return constructor.superTypes.first().withSourceProjections()
	if (this !is IrSimpleType || arguments.isEmpty()) return this
	fun project(arg: IrTypeArgument): IrTypeArgument {
		if (arg !is IrTypeProjection) return arg
		val type = arg.type
		if (type is IrCapturedType) return project(type.constructor.argument)
		val nested = type.withSourceProjections()
		return if (nested === type) arg else makeTypeProjection(nested, arg.variance)
	}
	val projected = arguments.map(::project)
	if (projected.indices.all { projected[it] === arguments[it] }) return this
	return buildSimpleType { arguments = projected }
}

/** Run `emit` with `callee`'s type frame closed against this call site — the type-level half of the `$default` scope.
 *
 *  EVERY rendering of a callee type into the caller's frame goes through here, because a type written in the callee's
 *  frame names a slot the caller either does not have or has filled with something else. That includes a default whose
 *  EXPRESSION reads nothing at all (its types are still the callee's), and it includes the type a binding is DECLARED
 *  with — reading `p.type` after the scope has been restored is the same bug one line later.
 *
 *  COMPOSES rather than replaces: a default may itself be a call filling a default of its own, and that inner frame
 *  closes against THIS one, which closes against the call site. Inner first, then whatever was already installed, so
 *  at any nesting depth every open type variable ends up closed against the outermost call site. */
internal fun <T> BirEmitter.withDefaultTypeScope(
	call: org.jetbrains.kotlin.ir.expressions.IrFunctionAccessExpression,
	callee: org.jetbrains.kotlin.ir.declarations.IrFunction,
	emit: () -> T,
): T {
	val saved = defaultTypeFrame
	val captured = linkedSetOf<org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol>()
	val here = callSiteSubstitutor(call, callee,
		allowCapturedArguments = true, capturedTypeParameters = captured)
		?: return emit()
	val hereArgs = if (captured.isEmpty()) here else callSiteSubstitutor(call, callee,
		allowCapturedArguments = true, preserveCapturedArguments = true)
	val callerBounds = saved.callerBounds.toMutableMap()
	val seen = HashSet<IrTypeParameter>()
	fun rememberCallerType(type: IrType, frame: DefaultTypeFrame) {
		fun walkClosed(closed: IrType) {
			(closed.classifierOrNull as? IrTypeParameterSymbol)?.owner?.let { parameter ->
				if (seen.add(parameter)) {
					val boundsFrame = frame.boundsFrame(parameter)
					callerBounds[parameter] = boundsFrame
					parameter.superTypes.forEach { rememberCallerType(it, boundsFrame) }
				}
			}
			if (closed is IrSimpleType) closed.arguments.forEach { (it as? IrTypeProjection)?.type?.let(::walkClosed) }
		}
		walkClosed(frame.values?.invoke(type) ?: type)
	}
	// These are call-site IR types: only the enclosing default frame applies here, not the new callee mapping.
	call.typeArguments.filterNotNull().forEach { rememberCallerType(it, saved) }
	listOfNotNull(dispatchReceiver(call)?.type, extensionReceiver(call)?.type, call.type)
		.forEach { rememberCallerType(it, saved) }
	val values: (IrType) -> IrType = { type ->
		val closed = here.substitute(type.withSourceProjections())
		saved.values?.invoke(closed) ?: closed
	}
	val arguments: (IrType) -> IrType? = { type ->
		// A standalone star is an argument, not an IrType. Decide it in
		// the owning frame before replacing a parameter with caller IR.
		if (type.classifierOrNull in captured) null else {
			val closed = hereArgs?.substitute(type.withSourceProjections()) ?: type
			if (saved.arguments == null) closed else saved.arguments.invoke(closed)
		}
	}
	return withDefaultTypeFrame(DefaultTypeFrame(values, arguments, callerBounds), emit)
}

/** The plan of the call currently being emitted. Every path that fills arguments runs inside a plan scope, so a
 *  missing plan is an internal invariant break rather than a shape to work around. [expr] installs one for every
 *  function-access node; four further sites install their own, because they emit a call from outside `expr`: an
 *  enum entry's initializer (expression position, so it takes a [CallPlan.wrap]), and an entry subclass's enum-super args
 *  plus a constructor's `this` and `super` delegation (DECLARATION position — no wrapping expression exists, so
 *  their bindings ride the declaration as `delegationBindings`). */
internal fun BirEmitter.callPlan(call: IrExpression): CallPlan =
	callPlans[call] ?: run {
		// Reported as a source-located compile error (which fails the build) rather than thrown: the emitter's own
		// bookkeeping is what is inconsistent, and the detached plan below keeps the rest of this file's emission
		// walking so the message reaches the user with a position.
		invariantBroken(call, "a call filled its arguments outside a call-evaluation plan scope")
		CallPlan(this)
	}
