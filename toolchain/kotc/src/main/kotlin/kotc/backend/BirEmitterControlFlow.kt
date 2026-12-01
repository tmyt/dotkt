package kotc.backend

import kotc.bir.TypeNode
import kotc.bir.*
import org.jetbrains.kotlin.backend.common.collectTailRecursionCalls
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility
import org.jetbrains.kotlin.ir.declarations.IrAnonymousInitializer
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.expressions.IrBlock
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrDelegatingConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrClassReference
import org.jetbrains.kotlin.ir.expressions.IrEnumConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrExpression
import org.jetbrains.kotlin.ir.expressions.IrExpressionBody
import org.jetbrains.kotlin.ir.declarations.IrEnumEntry
import org.jetbrains.kotlin.ir.expressions.IrGetEnumValue
import org.jetbrains.kotlin.ir.expressions.IrGetField
import org.jetbrains.kotlin.ir.expressions.IrGetObjectValue
import org.jetbrains.kotlin.ir.expressions.IrInstanceInitializerCall
import org.jetbrains.kotlin.ir.expressions.IrReturn
import org.jetbrains.kotlin.ir.expressions.IrSetField
import org.jetbrains.kotlin.ir.expressions.IrSetValue
import org.jetbrains.kotlin.ir.expressions.IrStringConcatenation
import org.jetbrains.kotlin.ir.expressions.IrThrow
import org.jetbrains.kotlin.ir.expressions.IrTry
import org.jetbrains.kotlin.ir.expressions.IrTypeOperatorCall
import org.jetbrains.kotlin.ir.expressions.IrTypeOperator
import org.jetbrains.kotlin.ir.expressions.IrWhen
import org.jetbrains.kotlin.ir.expressions.IrComposite
import org.jetbrains.kotlin.ir.expressions.IrContainerExpression
import org.jetbrains.kotlin.ir.expressions.IrDoWhileLoop
import org.jetbrains.kotlin.ir.expressions.IrVararg
import org.jetbrains.kotlin.ir.expressions.IrSpreadElement
import org.jetbrains.kotlin.ir.expressions.IrFunctionExpression
import org.jetbrains.kotlin.ir.expressions.IrPropertyReference
import org.jetbrains.kotlin.ir.expressions.IrFunctionReference
import org.jetbrains.kotlin.ir.expressions.IrGetClass
import org.jetbrains.kotlin.ir.declarations.IrLocalDelegatedProperty
import org.jetbrains.kotlin.ir.declarations.IrValueDeclaration
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.IrTypeProjection
import org.jetbrains.kotlin.ir.expressions.IrWhileLoop
import org.jetbrains.kotlin.ir.expressions.IrBreak
import org.jetbrains.kotlin.ir.expressions.IrContinue
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.util.classId
import org.jetbrains.kotlin.name.CallableId
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.resolveFakeOverride
import org.jetbrains.kotlin.ir.declarations.IrTypeParameter
import org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.classFqName
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.types.isUnit
import org.jetbrains.kotlin.ir.types.isNothing
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.ir.types.isBoxedArray
import org.jetbrains.kotlin.ir.types.isUnsignedType
import org.jetbrains.kotlin.ir.util.isPrimitiveArray
import org.jetbrains.kotlin.ir.util.isUnsignedArray
import org.jetbrains.kotlin.ir.util.defaultType
import org.jetbrains.kotlin.ir.types.makeNotNull
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.IrFileEntry
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageLocation
import java.io.File

/** A loop body: a block's statements, or a single bare statement (single-statement loop bodies). */
internal fun BirEmitter.loopBody(body: IrExpression?): List<BirStatement> = when (body) {
	null -> emptyList()
	else -> bodyStmts(body)
}

/** Wrap a statement-position control transfer ([xfer] = a `goto`/`break`/`continue` node) so it can sit in an
 *  EXPRESSION slot (a `break`/`continue` used as an `if`/`when` branch value). The transfer runs first and jumps
 *  away; the `throw null` result is unreachable dead code that gives the valueBlock a well-formed result which
 *  never falls through to the surrounding merge — so the merge keeps only the live branch's type. */
internal fun BirEmitter.breakContinueExpr(xfer: List<BirStatement>): BirValueBlock =
	sourceValueBlock(xfer, BirThrowExpression(nullConstant()))

internal fun BirEmitter.breakContinueExpr(xfer: BirStatement): BirValueBlock = breakContinueExpr(listOf(xfer))

/** The result of a valueBlock that never falls through (a control transfer already left it): `throw null`, dead code
 *  the surrounding merge must not take a type from. The throw, rather than its null operand, never returns. */
private fun BirEmitter.unreachableResult(): BirExpression = BirThrowExpression(nullConstant())

/** The standard tail-call optimization: a self-tail-call in a `tailrec` fn becomes a back-jump to the method's
 *  entry after reassigning the parameters to the call's arguments (Kotlin/JVM's own `tailrec` lowering, which our
 *  pipeline skips because it runs Fir2Ir straight into our backend, no JVM lowerings — so without this deep tail
 *  recursion overflows the CLR stack; §2b). The call sits in an EXPRESSION slot (`return f(...)`, or a `when`/`if`
 *  branch feeding the return), so we emit a `valueBlock`: evaluate every argument into a temp FIRST (so a later arg
 *  reading an earlier param — `f(n-1, acc+n)` — is not corrupted by the reassignment), reassign each param (a
 *  `setLocal` on a param name emits `starg`), then `goto` the entry label. The block's result is an unreachable
 *  `throwExpr` (the jump already left), mirroring [breakContinueExpr] — the surrounding `return` never executes. */
internal fun BirEmitter.tailrecJump(call: IrCall, ctx: BirEmitter.TailrecCtx): BirValueBlock {
	data class Reassign(val name: String, val tmp: String, val value: BirExpression, val type: org.jetbrains.kotlin.ir.types.IrType)
	val reassigns = ArrayList<Reassign>()
	ctx.fn.parameters.forEachIndexed { i, p ->
		// The dispatch receiver of a member `tailrec` self-call is the SAME `this` (Kotlin requires it) — never reassigned.
		if (p.kind == IrParameterKind.DispatchReceiver) return@forEachIndexed
		val arg = call.arguments.getOrNull(i) ?: return@forEachIndexed
		val name = if (p.kind == IrParameterKind.ExtensionReceiver) extensionReceiverSlotName(ctx.fn) else p.name.asString()
		reassigns.add(Reassign(name, "__tailrec_${ctx.startLabel}_$i", coerceValue(arg, p.type), p.type))
	}
	val stmts = ArrayList<BirStatement>()
	reassigns.forEach { stmts.add(BirVariable(name = it.tmp, type = birType(it.type), init = BirField.Value(it.value))) }
	reassigns.forEach { stmts.add(BirSetLocal(it.name, BirLocal(it.tmp))) }
	stmts.add(BirGoto(ctx.startLabel))
	return sourceValueBlock(stmts = stmts, result = unreachableResult())
}

/** `while(c){B}` -> CFG block: `START: if(!c) goto END; B; goto START; END:`. continue->START, break->END. */
internal fun BirEmitter.cfgWhile(node: IrWhileLoop): BirBlock {
	val start = cfgFresh(); val end = cfgFresh()
	cfgLoopStack.add(Triple(node, start, end))
	val body = loopBody(node.body)
	cfgLoopStack.removeAt(cfgLoopStack.size - 1)
	val parts = ArrayList<BirStatement>()
	parts.add(BirLabel(start))
	sourcePoint(node.condition)?.let { parts.add(it) }
	parts.add(BirBranchIf(end, false, expr(node.condition)))
	parts.addAll(body)
	parts.add(hiddenSourcePoint)
	parts.add(BirGoto(start))
	parts.add(BirLabel(end))
	return BirBlock(parts)
}

/** `do{B}while(c)` -> CFG: `START: B; CONT: if(c) goto START; END:`. continue->CONT, break->END. */
internal fun BirEmitter.cfgDoWhile(node: IrDoWhileLoop): BirBlock {
	val start = cfgFresh(); val cont = cfgFresh(); val end = cfgFresh()
	cfgLoopStack.add(Triple(node, cont, end))
	val body = loopBody(node.body)
	cfgLoopStack.removeAt(cfgLoopStack.size - 1)
	val parts = ArrayList<BirStatement>()
	parts.add(BirLabel(start))
	parts.addAll(body)
	parts.add(BirLabel(cont))
	sourcePoint(node.condition)?.let { parts.add(it) }
	parts.add(BirBranchIf(start, true, expr(node.condition)))
	parts.add(BirLabel(end))
	return BirBlock(parts)
}

/** A Kotlin `for (x in a..b / array)` -> a BIR counter loop / indexed array loop, or null. */
internal fun BirEmitter.birForLoop(block: IrBlock): BirStatement? {
	val iterVar = block.statements.getOrNull(0) as? IrVariable
	val whileLoop = block.statements.getOrNull(1) as? IrWhileLoop
	val bodyBlock = whileLoop?.body as? IrBlock
	val loopVar = bodyBlock?.statements?.getOrNull(0) as? IrVariable
	if (iterVar == null || bodyBlock == null || loopVar == null) return null
	val source = (iterVar.initializer as? IrCall)?.let { dispatchReceiver(it) ?: extensionReceiver(it) }
	val body = sourceScopedStatements(bodyBlock) { bodyBlock.statements.drop(1).flatMap { stmt(it) } }
	// `for (x in array)` -> an indexed loop (avoids the kotlin iterator types). No `elem`: bir2cir derives the
	// loop-variable element type off the array operand's (now faithful) type.
	if (source != null && isArrayType(source.type))
		return BirForArray(whileLoop.label, localSlotName(loopVar), expr(source), body)
	// NON-array for-loops: kotc no longer classifies the source at all — whether it is a counted RANGE, an
	// `a downTo b` counter, a stdlib collection, a `kotlin.sequences.Sequence`, or a dll2klib-projected .NET
	// enumerable are each a `kotlin.ranges.*`/`kotlin.collections.*` FQN, a `downTo` operator identity, or a
	// .NET-type / `@Clr` resolution against the reference assemblies — a Kotlin<->CLR relation that belongs in
	// bir2cir. kotc emits ONE faithful `forIn` for EVERY non-array source: the FAITHFUL source + its runtime type
	// token (`srcType`) + the element type (`elem`, a pure Kotlin loop-var fact) + the loop body, plus the
	// `fallback` = the frontend-provided FIR-desugared iterator-protocol block.
	// bir2cir's ForInLowering dispatches it: a counted range (IntRange, or IntProgression in a stdlib self-build)
	// -> `forRange`; an `a downTo b` in a consumer build -> a counted `for`; a `kotlin.sequences.Sequence` or a
	// .NET enumerable (any build), or a stdlib collection in a stdlib self-build -> `forEachInline` (GetEnumerator);
	// anything else -> the `fallback`. NO CLR/stdlib classification leaves kotc.
	//
	// `elem` = the source's first type arg, else the loop var's type — bir2cir reads it verbatim when it turns a
	// `forIn` into `forEachInline`.
	val elem = (source?.type as? IrSimpleType)?.arguments?.firstOrNull()
		?.let { (it as? IrTypeProjection)?.type }?.let(::birType) ?: birType(loopVar.type)
	if (source != null)
		return BirForIn(whileLoop.label, elem, expr(source), birType(source.type), localSlotName(loopVar),
			body, BirBlock(block.statements.flatMap { stmt(it) }))
	return null
}

internal fun BirEmitter.tryStmt(node: IrTry): BirTry {
	val catches = node.catches.map { c ->
		val p = c.catchParameter
		// Use birType so a USER exception class catches as its own type (`@AppErr`), not `object`
		// (which degrades to System.Object — an unverifiable catch).
		BirCatch(birType(p.type), localSlotName(p), bodyStmts(c.result))
	}
	val finally = node.finallyExpression?.let { bodyStmts(it) }
	return BirTry(birType(node.type), bodyStmts(node.tryResult), catches, finally)
}

internal fun BirEmitter.bodyStmts(e: IrExpression): List<BirStatement> =
	// A sole for-loop is itself an IrBlock; preserve it for stmt's structured-loop projection.
	if (e is IrBlock && e.origin?.toString() != "FOR_LOOP") sourceScopedStatements(e) { e.statements.flatMap { stmt(it) } } else stmt(e)

/** `try`/`catch` in value position -> a temp local assigned in each branch, returned via a valueBlock. */
internal fun BirEmitter.tryExpr(node: IrTry): BirValueBlock {
	val tv = "dotkt\$tryval${scopeCounter++}"
	var anyNull = false
	val (tryBody, tryNull) = assignBranch(node.tryResult, tv)
	if (tryNull) anyNull = true
	val catches = node.catches.map { c ->
		val p = c.catchParameter
		val (body, catchNull) = assignBranch(c.result, tv)
		if (catchNull) anyNull = true
		// birType (matching tryStmt) so the catch type stays the Kotlin FQN that bir2cir lowers via @ClrTypeAlias —
		// a USER exception class catches as its own `@AppErr`, a stdlib one as its BCL alias.
		BirCatch(birType(p.type), localSlotName(p), body)
	}
	val finally = node.finallyExpression?.let { bodyStmts(it) }
	val tryS = BirTry(TypeNode.Fqn("kotlin.Unit"), tryBody, catches, finally)
	// The branches all assign into the shared temp `tv`, so `tv`'s declared type IS this join's Kotlin type.
	// `joinNullBranch` is the FRONTEND FACT beside it: the frontend resolved the join to a NON-nullable type while
	// some branch's result may be `null` — the substituted-generic / stdlib-inline-splice shape that drops the `?`
	// (#56/#126). Whether the physical slot must then widen to `Nullable<V>` is a question about VALUE-ness, and
	// bir2cir's ValueJoinNullWidening answers it. The fact rides the declaration this emitter just MINTED, which is
	// what makes it a statement about this join and not a guess about some local that happens to sit nearby.
	// It also rides the valueBlock ROOT, which carries no type and so widens nothing: that copy is what lets an
	// ENCLOSING join see this one as a null-yielding branch (see [yieldsNullAtJoin]). The `result` here is a read of
	// the temp, so the root fact cannot be re-derived from it — this join states it directly.
	val bt = birType(node.type)
	val nullBranch = bt !is TypeNode.Nullable && anyNull
	return sourceValueBlock(
		stmts = listOf(BirVariable(tv, bt, joinNullBranch = true.takeIf { nullBranch }), tryS),
		result = BirLocal(tv),
		yieldsNull = nullBranch,
	)
}

/** Evaluate an authored value at a source boundary without changing the type or evaluation order. */
internal fun BirEmitter.sourceMarkedValue(node: IrExpression): BirExpression {
	val value = expr(node)
	return sourcePoint(node)?.let { sourceValueBlock(stmts = listOf(it), result = value) } ?: value
}

/** Like [bodyStmts], but the branch's final value-expression is assigned to `tv` (a value already throws/returns
 *  -> emitted as-is). For try-as-expression: each branch leaves its result in the temp. Returns the emitted
 *  statements paired with whether this branch MAY LEAVE THE JOIN NULL — decided on the EMITTED result, because that
 *  is where a nested join's own verdict and the emitter's own `valueBlock` wrapping are visible; [yieldsNullAtJoin]
 *  states which emitted shapes count. A nullable Nothing literal is a real null value and must be assigned;
 *  only non-null Nothing transfers control without producing a result. */
internal fun BirEmitter.assignBranch(e: IrExpression, tv: String): Pair<List<BirStatement>, Boolean> {
	val (result, scope) = withSourceScope(e) { assignBranchCore(e, tv) }
	return sourceScopeStatements(result.first, scope) to result.second
}

private fun BirEmitter.assignBranchCore(e: IrExpression, tv: String): Pair<List<BirStatement>, Boolean> {
	// The branch's Kotlin type owns Unit coercion, including empty blocks and declaration-final blocks.
	// Execute every statement first; only normal completion reaches the explicit Unit result assignment.
	if (e.type.isUnit()) {
		val body = bodyStmts(e)
		val unit = BirConstant(TypeNode.Fqn("kotlin.Unit"), BirLiteral.NullLiteral)
		return (body + BirSetLocal(tv, unit)) to false
	}
	val stmts = if (e is IrBlock) e.statements else listOf(e)
	val pre = stmts.dropLast(1).flatMap { stmt(it) }
	val last = stmts.lastOrNull()
	var yieldsNull = false
	val tail = when {
		last is IrExpression && !last.type.isNothing() -> {
			val value = expr(last)
			yieldsNull = value.yieldsNullAtJoin()
			listOf(BirSetLocal(tv, value))
		}
		last != null -> stmt(last)
		else -> emptyList()
	}
	return (pre + tail) to yieldsNull
}

/**
 * Statement-position `if`/`when` -> CFG branches (E-0.5 §5.3): each non-else branch is
 * `brIf NEXT (!cond); body; goto END; NEXT:`; the else body falls through to `END:`. Expression-position
 * if/when keep the value form (`ternary`, via expr). Mixes freely with CFG loops (break/return inside work).
 */
internal fun BirEmitter.cfgWhen(node: IrWhen): BirBlock {
	val end = cfgFresh()
	val parts = ArrayList<BirStatement>()
	for (br in node.branches) {
		val isElse = (br.condition as? IrConst)?.value == true
		if (isElse) {
			parts.addAll(stmt(br.result))
		} else {
			val next = cfgFresh()
			sourcePoint(br.condition)?.let { parts.add(it) }
			parts.add(BirBranchIf(next, false, expr(br.condition)))
			parts.addAll(stmt(br.result))
			parts.add(hiddenSourcePoint)
			parts.add(BirGoto(end))
			parts.add(BirLabel(next))
		}
	}
	parts.add(BirLabel(end))
	return BirBlock(parts)
}

/**
 * Bind a subject/receiver expression for exactly-ONCE evaluation before splicing it into several use sites.
 * A STABLE expression splices directly — re-reading it is free and side-effect-free. Anything else gets a
 * temp local (returned as a `var` statement for a wrapping valueBlock) and the use sites splice the local
 * READ: splicing the rendered initializer JSON itself re-evaluates it per splice (the when-subject /
 * safe-call / range-membership double-eval defect).
 * The stability question has ONE implementation, [isStableValue] — the same one the call-evaluation plan
 * records as a binding's `stable`. This site asks it about a splice rather than about a binding, but it is
 * the same question ("re-readable, and free to move past another value"), so it must not be re-derived here.
 * Returns (varStmtJson or null-if-stable, useJson). Only safe where the expression is suspension-free —
 * expression position is; a suspend call there just renders plainly with `"suspendCall":true` for bir2cir.
 */
internal fun BirEmitter.bindOnce(init: IrExpression, type: IrType, prefix: String): Pair<BirVariable?, BirExpression> {
	if (isStableValue(init)) return null to expr(init)
	val tv = "$prefix${scopeCounter++}"
	// A FLEXIBLE/PLATFORM generic-param subject `T!` (`{t:oblivious,of:tv}`, a .NET generic's un-annotated member, #8)
	// must NOT become a `gp:T` local: `!T` cannot hold null when T is instantiated with a value type, and the `isinst`
	// REF result stored into a `!T` slot is unverifiable ([found ref 'T'][expected value 'T'] — the stdlib's documented
	// "never hold a V? in a local" rule, ClrMapDefaults.kt). Erase to object: every use site of such a subject is
	// ref-typed (objEq null-check / objMethod / ref member).
	// The NULLABLE twin (`{t:nullable,of:tv}`, `x as? T`) is NOT decided here: `Nullable(Tv)` is object-erased at
	// every slot — body locals included — by bir2cir's uniform erasure (#86), which is where a CLR-representation
	// decision belongs. `Oblivious(Tv)` is not part of that family (an open platform `T!` reaching a REFERENCED .NET
	// generic's `!T` member must stay `!T` there), so its subject-temp erasure still has no bir2cir counterpart.
	val bt = birType(type)
	val vt = if (bt is TypeNode.Oblivious && bt.of is TypeNode.Tv) OBJ else bt
	return kotc.bir.BirVariable(name = tv, type = vt, init = kotc.bir.BirField.Value(expr(init))) to
		kotc.bir.BirLocal(tv)
}

internal fun BirEmitter.blockExpr(block: IrBlock): BirExpression {
	// `object : I { … }` -> a synthetic named class (lifted) + `new`. Instance fields are real fields;
	// captured outer values (incl. the enclosing `this`) become extra ctor params / capture fields.
	if (block.origin?.toString() == "OBJECT_LITERAL") {
		val anon = block.statements.filterIsInstance<IrClass>().firstOrNull()
		if (anon != null) {
			// A member call can ask for the anonymous receiver's owner before it renders the receiver expression.
			// typeName therefore owns the one-time allocation; reuse it here instead of minting a second identity.
			val cname = typeName(anon)
			val captured = capturedVarsForObject(anon)
			// Writing an outer local through the object goes through its heap ref-cell: the module-wide scan
			// (BirEmitter.initRefCells) already promoted every captured-and-mutated `var`, so `isRefCell(it)` holds
			// here — the shape is SUPPORTED. Reaching the branch below means an assigned capture was not a mutable local,
			// which valid frontend IR cannot produce: a Kotlin parameter cannot be assigned.
			if (captured.any { it in mutatedIn(anon) && !isRefCell(it) })
				return invariantBroken(block, "an object expression writes a captured outer variable that was not " +
					"promoted to a heap ref-cell")
			// Capturing an ENCLOSING TYPE PARAMETER (`fun <T> mk(v:T) = object : Box<T> { ... }`, or an inlined object
			// whose supertype/captures resolve to the enclosing `T`): sourceClassDefinition makes the synthesized class GENERIC over
			// the params its members reference (reified CLR generics), recording them in `liftedTypeArgNames`. The `new`
			// site must then INSTANTIATE it with the enclosing args — bracket those `gp:` tokens onto the constructed type
			// (they resolve at THIS site, i.e. the enclosing method/type scope). Mirrors newClosure/newSam's `typeArgs`.
			val capPairs = captureFieldPairs(anon, captured)
			// Save any PRIOR binding for each captured decl: when this object literal is nested inside a capturing
			// closure/object that captures the SAME outer var (`element`), the enclosing frame already bound it to
			// its OWN field. Blindly `remove`ing after sourceClassDefinition would clobber that, so the capture VALUE below would
			// mis-render as a bare `local element` (the enclosing `this.element` is out of scope at the `new` site ->
			// ilemit "load unknown var"). Restore the prior binding instead — mirrors the closure path (lambda()).
			val savedSubst = capPairs.associate { (decl, _) -> decl to captureSubst[decl] }
			capPairs.forEach { (decl, fname) ->
				captureSubst[decl] = kotc.bir.BirFieldGet(ownerType = TypeNode.Fqn(cname), recv = kotc.bir.BirThis(), name = fname)
			}
			localClassCaptures[anon] = captured
			liftedTypes.add(sourceClassDefinition(anon, capPairs, captureEnclosingGenerics = true, generated = true))
			capPairs.forEach { (decl, _) -> val prev = savedSubst[decl]; if (prev != null) captureSubst[decl] = prev else captureSubst.remove(decl) }
			// Instantiate the flattened generic anon with the captured params rendered in THIS (enclosing) scope
			// (`liftedCaptureArgs` honors any active inline `typeArgSubst`, else the enclosing `tv`) — shared with the
			// var-slot birType / member-access ownerSpec so all three name the SAME `dotkt$objN<T>`.
			val liftedCaps = liftedCaptureArgs(anon)
			// Capture values are evaluated in the OUTER context (this frame's captureSubst restored above).
			val capArgs = captured.map { capValueExpr(it) }
			val capArgTypes = capPairs.map { (decl, _) -> captureFieldType(decl) }
			val newType = if (liftedCaps.isEmpty()) TypeNode.Fqn(cname) else TypeNode.Fqn(cname, liftedCaps)
			val construction = block.statements.lastOrNull() as? IrConstructorCall
				?: return invariantBroken(block, "an object literal has no selected constructor call")
			val identity = declarationIdForPhysicalAllocation(construction.symbol.owner)
			return BirNew(newType, capArgs, argTypes = capArgTypes, constructorDeclarationId = identity)
		}
	}
	// `when (subject)` lowers to `{ val tmp = subject; WHEN }` in expression position. The subject is bound
	// ONCE (bindOnce): the old code stored valSubst[key] = the RENDERED initializer JSON, so every IrGetValue
	// of the subject re-spliced — and re-EVALUATED — it (a when-subject call ran once per branch test; a
	// safe-call receiver ran twice).
	val tmp = block.statements.getOrNull(0) as? IrVariable
	val whenExpr = block.statements.getOrNull(1) as? IrWhen
	val origin = block.origin
	// An ordinary `{ var x = ...; if/when (...) ... }` has the same shape, but its declaration
	// must keep its identity for writes and captures. Only Kotlin's subject-bearing constructs bind a subject.
	val hasSubject = origin == IrStatementOrigin.WHEN || origin == IrStatementOrigin.SAFE_CALL || origin == IrStatementOrigin.ELVIS
	if (hasSubject && block.statements.size == 2 && tmp != null && whenExpr != null && tmp.initializer != null) {
		val key = tmp
		// Preserve an active projection if the same IR declaration is emitted recursively.
		val saved = valSubst[key]
		val wasUnwrapped = key in valSubstUnwrapped
		fun restore() {
			if (saved != null) valSubst[key] = saved else valSubst.remove(key)
			if (wasUnwrapped) valSubstUnwrapped.add(key) else valSubstUnwrapped.remove(key)
		}
		// `a?.member` where member is a value type -> Nullable<T>: bind `a` once, then null-gate. A nullable
		// VALUE-type receiver (`Char?`) is gated by HasValue and the member sees the UNWRAPPED .Value (the
		// ELVIS shape below) — splicing the raw Nullable<T> where the element is required emitted invalid IL
		// (e.g. `conv int` over a Nullable<char> -> InvalidProgramException).
		if (origin == IrStatementOrigin.SAFE_CALL) nullableElem(block.type)?.let { elem ->
			val (subjVar, subj) = bindOnce(tmp.initializer!!, tmp.type, "__nv")
			val recvElem = nullableElem(tmp.type)
			// #198: when the accessed member is ITSELF value-nullable (`b?.n` with `val n: Int?`), `b.n` already
			// evaluates to a `Nullable<T>`, and `b?.n` flattens to that SAME `Nullable<T>` (elem equality is
			// guaranteed - both this member type and block.type carry the same element). Wrapping it in
			// `nullableWrap` would `newobj Nullable<T>(Nullable<T>)` (ilemit EmitNativeClrNullableWrap over an
			// already-nullable value) -> InvalidProgram. Emit the member verbatim in the present arm instead.
			val memberAlreadyNullable = nullableElem(whenExpr.branches.last().result.type) != null
			fun present(member: BirExpression): BirExpression =
				if (memberAlreadyNullable) member else kotc.bir.BirNullableWrap(elem = elem, e = member)
			val core: BirExpression
			if (recvElem != null) {
				valSubst[key] = kotc.bir.BirNullableValue(elem = recvElem, e = subj)
				valSubstUnwrapped.add(key)   // receiver already reads .Value -> the value-nullable unwrap helpers must not re-wrap
				val member = expr(whenExpr.branches.last().result)
				core = kotc.bir.BirConditional(cond = kotc.bir.BirNullableHasValue(elem = recvElem, e = subj), thenValue = present(member), elseValue = kotc.bir.BirNullableNull(elem))
			} else {
				valSubst[key] = subj
				val nullCheck = expr(whenExpr.branches.first().condition)
				val member = expr(whenExpr.branches.last().result)
				core = kotc.bir.BirConditional(cond = nullCheck, thenValue = kotc.bir.BirNullableNull(elem), elseValue = present(member))
			}
			restore()
			return if (subjVar == null) core
			else sourceValueBlock(type = birType(block.type), stmts = listOf(subjVar), result = core)
		}
		// `nv ?: d` where nv is a Nullable<T> -> evaluate once, then HasValue ? Value : d.
		if (origin == IrStatementOrigin.ELVIS) nullableElem(tmp.type)?.let { elem ->
			val nv = "__nv${scopeCounter++}"
			val init = expr(tmp.initializer!!)
			// ELVIS lowers to `when { tmp == null -> fallback; else -> tmp }`:
			// branches[0].result is the fallback; branches.last() is tmp (ignored — we read .Value).
			val elseResult = expr(whenExpr.branches.first().result)
			val nvLoc = kotc.bir.BirLocal(nv)
			return sourceValueBlock(
				type = null,
				stmts = listOf(BirVariable(name = nv, type = TypeNode.Nullable(elem), init = BirField.Value(init))),
				result = kotc.bir.BirConditional(cond = kotc.bir.BirNullableHasValue(elem = elem, e = nvLoc), thenValue = kotc.bir.BirNullableValue(elem = elem, e = nvLoc), elseValue = elseResult),
			)
		}
		val (subjVar, subj) = bindOnce(tmp.initializer!!, tmp.type, "__subj")
		val declaredSubject = subjVar?.copy(sourceLocal = sourceLocal(tmp))
		valSubst[key] = subj
		val result = ternary(whenExpr)
		restore()
		// The wrapping valueBlock carries the when's result type: the old bare `cond` surfaced it (ternary's
		// "type"), and bir2cir's call-arg type inference sniffs the argument node's type field.
		return if (declaredSubject == null) result
		else withSourceScope(block) {
			sourceValueBlock(type = birType(whenExpr.type), stmts = listOf(declaredSubject), result = result)
		}.let { (value, scope) -> value.copy(sourceScope = scope) }
	}
	return containerValue(block)
}

// A composite introduces no source scope. Its prefix runs in order and its
// last expression supplies the value, just like the ordinary tail of a block.
internal fun BirEmitter.containerValue(block: IrContainerExpression): BirExpression {
	val (value, scope) = withSourceScope(block) { containerValueCore(block) }
	if (scope == null) return value
	return if (value is kotc.bir.BirValueBlock) value.copy(sourceScope = scope)
		else kotc.bir.BirValueBlock(stmts = emptyList(), result = value, sourceScope = scope)
}

private fun BirEmitter.containerValueCore(block: IrContainerExpression): BirExpression {
	val last = block.statements.lastOrNull()
	// After the specialized paths, a Unit-valued block executes every statement and produces Unit.
	// A Nothing tail never produces that value, even if IR gives its enclosing block the Unit type;
	// retain the terminal expression below. Physical Unit representation belongs to bir2cir.
	if (block.type.isUnit() && !(last is IrExpression && last.type.isNothing()))
		return sourceUnitAfter(if (block is IrComposite) block.statements.flatMap { stmt(it) } else bodyStmts(block),
			transparentScope = block is IrComposite)
	// A value or terminal block: emit its preceding statements, then the last expression.
	// e.g. `{ counter++ }` lowers to `{ val <unary> = counter; counter = counter + 1; <unary> }` — dropping the
	// leading statements would lose the temp + the assignment.
	if (block.statements.size > 1 && last is IrExpression) {
		val pre = block.statements.dropLast(1).flatMap { stmt(it) }
		return sourceValueBlock(stmts = pre, result = expr(last), transparentScope = block is IrComposite)
	}
	return (last as? IrExpression)?.let { expr(it) } ?: BirConstant(TypeNode.Fqn("kotlin.Unit"), BirLiteral.NullLiteral)
}

internal fun BirEmitter.ternary(node: IrWhen): BirExpression {
	// Fold right-to-left into nested conditionals. The branches carry the when's result type, so a value-type
	// nullable result (`Int?`) gets its `T`/`null` branches coerced to Nullable<T> at emit (see EmitCond).
	// GOTCHA: an inlined `takeIf` etc. yields `if (c) x else null` whose joined type is a value primitive with
	// a bare `null` branch — but the emitted cond type comes out non-nullable (`kotlin.Int`). Two shapes reach
	// here: (1) the FIR `.type` is the non-null `Int` (the `T?` rides the fn return), or (2) `takeIf`'s generic
	// `T?` result, where `birType` substitutes `T -> kotlin.Int` and DROPS the `?`. Both are the same FRONTEND
	// FACT — a non-nullable join type with a `null`-yielding branch — recorded here as `joinNullBranch` on every
	// level of the emitted chain; bir2cir's ValueJoinNullWidening decides whether the physical slot has to widen
	// (it does for a VALUE join, where the alternative is a null reference stored over an `int`; a reference join
	// keeps its type, since a reference holds null already). The verdict is taken on the EMITTED result, because
	// that is where a nested join's own verdict and this emitter's own `valueBlock` wrapping are visible —
	// [yieldsNullAtJoin] states exactly which emitted shapes count. Each branch result is emitted exactly once.
	val authored = node.origin == IrStatementOrigin.IF || node.origin == IrStatementOrigin.WHEN
	val branches = node.branches.map { b ->
		Triple((b.condition as? IrConst)?.value == true, b.condition,
			if (authored) sourceMarkedValue(b.result) else expr(b.result))
	}
	val nullBranch = branches.any { it.third.yieldsNullAtJoin() }
	val bt = birType(node.type)
	val joinFact = true.takeIf { nullBranch && bt !is TypeNode.Nullable }
	var acc: BirExpression = BirConstant(TypeNode.Fqn("kotlin.Unit"), BirLiteral.NullLiteral)
	for ((isElse, cond, result) in branches.asReversed()) {
		acc = if (isElse) result
		else BirConditional(expr(cond), result, acc, joinNullBranch = joinFact, type = bt)
	}
	return acc
}
