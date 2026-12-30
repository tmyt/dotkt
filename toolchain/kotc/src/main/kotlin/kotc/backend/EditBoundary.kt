@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class,
	org.jetbrains.kotlin.compiler.plugin.ExperimentalCompilerApi::class)

package kotc.backend

import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.backend.common.lower.DeclarationIrBuilder
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.jetbrains.kotlin.fir.declarations.FirAnonymousFunction
import org.jetbrains.kotlin.fir.declarations.FirFunction
import org.jetbrains.kotlin.fir.declarations.InlineStatus
import org.jetbrains.kotlin.fir.types.FirResolvedTypeRef
import org.jetbrains.kotlin.fir.types.functionTypeKind
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.builders.irBlock
import org.jetbrains.kotlin.ir.builders.irGet
import org.jetbrains.kotlin.ir.builders.irTemporary
import org.jetbrains.kotlin.ir.builders.irCall
import org.jetbrains.kotlin.ir.builders.irInt
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.expressions.*
import org.jetbrains.kotlin.ir.types.classOrNull
import org.jetbrains.kotlin.ir.types.isNullable
import org.jetbrains.kotlin.ir.types.isUnit
import org.jetbrains.kotlin.ir.util.hasAnnotation
import org.jetbrains.kotlin.ir.visitors.IrElementTransformerVoid
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.transformChildrenVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.name.CallableId
import org.jetbrains.kotlin.name.ClassId
import org.jetbrains.kotlin.name.FqName
import org.jetbrains.kotlin.name.Name

// The provider declares Kotlin APIs. Parse once per invocation; bind the symbols
// in the source file's own visibility context before inserting calls.
internal class EditBoundaryContract(profile: String) {
	private val fields = profile.split(':').also { require(it.size >= 5) }
	val scope = ClassId.topLevel(FqName(fields[0]))
	val receiver = FqName(fields[1])
	val owner = ClassId.topLevel(FqName(fields[2]))
	val begin = CallableId(owner, Name.identifier(fields[3]))
	val end = CallableId(owner, Name.identifier(fields[4]))
	val exclusions = fields.drop(5).map { ClassId.topLevel(FqName(it)) }
}

internal val editBoundaryKey = CompilerConfigurationKey<EditBoundaryContract>("Development adapter scoped group calls")

// The adapter specifies Kotlin APIs. Inject before the plugin, inside the
// original body, so the plugin owns restart, skip and hidden parameter flow.
internal class EditBoundary(private val context: IrPluginContext, profile: EditBoundaryContract, file: IrFile) {
	private val finder = context.finderForSource(file)
	private val scopeId = profile.scope
	private val scope = requireNotNull(finder.findClass(scopeId)) { "Unknown edit ScopeAnnotation: $scopeId" }
	private val excluded = profile.exclusions.map {
		requireNotNull(finder.findClass(it)) { "Unknown edit exclusion annotation: $it" }
	}
	private val accessor = profile.receiver.let {
		requireNotNull(finder.findProperties(CallableId(it.parent(), it.shortName())).singleOrNull()?.owner?.getter) {
			"Expected one readable edit GroupReceiver: $it"
		}.symbol
	}
	private val open = requireNotNull(finder.findFunctions(profile.begin).singleOrNull()) { "Expected one BeginGroup: ${profile.begin}" }
	private val close = requireNotNull(finder.findFunctions(profile.end).singleOrNull()) { "Expected one EndGroup: ${profile.end}" }

	init {
		val receiver = accessor.owner
		val owner = requireNotNull(finder.findClass(profile.owner)) { "Unknown GroupOwner: ${profile.owner}" }
		require(receiver.parameters.isEmpty() && receiver.typeParameters.isEmpty() &&
			receiver.returnType.classOrNull == owner && !receiver.returnType.isNullable()) {
			"Edit group receiver must be a top-level property of type ${profile.owner}"
		}
		// These are direct calls to provider-selected symbols, not overload resolution.
		fun validMember(method: IrSimpleFunction, arity: Int) =
			!method.isSuspend && method.typeParameters.isEmpty() && method.returnType.isUnit() &&
				method.parameters.size == arity + 1 &&
				method.parameters.first().kind == IrParameterKind.DispatchReceiver &&
				method.parameters.first().type.classOrNull == owner
		require(validMember(open.owner, 1) && open.owner.parameters[1].kind == IrParameterKind.Regular &&
			open.owner.parameters[1].type == context.irBuiltIns.intType && validMember(close.owner, 0)) {
			"Edit group methods must take (Int) and () respectively and return Unit"
		}
	}

	// A literal is fixed in a normal build, but not across saves. Pass
	// editable inputs as values so the plugin compares them at runtime
	// instead of propagating "static" into a callee's remembered captures.
	private fun inputs(fn: IrSimpleFunction, tracked: (IrConst) -> Boolean) {
		fn.body?.transformChildrenVoid(object : IrElementTransformerVoid() {
			override fun visitFunction(declaration: IrFunction) = declaration

			override fun visitConst(expression: IrConst): IrExpression {
				if (!tracked(expression)) return expression
				val builder = DeclarationIrBuilder(context, fn.symbol, expression.startOffset, expression.endOffset)
				return builder.irBlock(resultType = expression.type) {
					+irGet(irTemporary(expression, isMutable = true))
				}
			}
		})
	}

	fun manages(fn: IrSimpleFunction, source: FirFunction): Boolean {
		// Inferred argument lambdas have the plugin's function type kind,
		// not necessarily an annotation on their function or expression.
		val kind = ((source as? FirAnonymousFunction)?.typeRef as? FirResolvedTypeRef)
			?.coneType?.functionTypeKind(source.moduleData.session)
		return fn.hasAnnotation(scope) || kind?.annotationOnInvokeClassId == scopeId
	}

	fun wrap(fn: IrSimpleFunction, source: FirFunction, expression: IrFunctionExpression?, tracked: (IrConst) -> Boolean): IrConst? {
		inputs(fn, tracked)
		// In-place content has no independent restart frame. Its literals
		// are still inputs of the caller and must stay observable.
		if (source is FirAnonymousFunction &&
			(source.inlineStatus == InlineStatus.Inline || source.inlineStatus == InlineStatus.CrossInline)) return null
		if (fn.isInline || !fn.returnType.isUnit() ||
			excluded.any { fn.hasAnnotation(it) || expression?.type?.hasAnnotation(it) == true }) return null
		val body = fn.body as? IrBlockBody ?: return null
		// Do not introduce unmatched groups on control flow leaving this scope.
		val tail = (body.statements.lastOrNull() as? IrReturn)?.takeIf {
			it.returnTargetSymbol == fn.symbol && it.value.type.isUnit()
		}
		var exits = false
		body.acceptChildrenVoid(object : IrVisitorVoid() {
			override fun visitElement(element: IrElement) {
				if (element is IrReturn && element !== tail && element.returnTargetSymbol == fn.symbol) exits = true
				element.acceptChildrenVoid(this)
			}
		})
		if (exits) return null
		if (tail != null) body.statements[body.statements.lastIndex] = tail.value
		val builder = DeclarationIrBuilder(context, fn.symbol)
		val epoch = builder.irInt(Int.MIN_VALUE)
		// A custom getter need not return the same object on a second read.
		val receiver = builder.scope.createTemporaryVariable(builder.irCall(accessor), "editGroup")
		body.statements.add(0, receiver)
		body.statements.add(1, builder.irCall(open).apply {
			dispatchReceiver = builder.irGet(receiver)
			arguments[arguments.lastIndex] = epoch
		})
		body.statements.add(builder.irCall(close).apply { dispatchReceiver = builder.irGet(receiver) })
		return epoch
	}
}
