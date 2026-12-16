package kotc.backend

import java.util.IdentityHashMap
import kotc.bir.BirExpression
import kotc.bir.BirExpressionQuote
import kotc.bir.BirLiteral
import kotc.bir.BirQuoteCapture
import kotc.bir.BirQuotedBinary
import kotc.bir.BirQuotedCall
import kotc.bir.BirQuotedOperation
import kotc.frontend.ClrStaticOwners
import kotc.frontend.SelectedCallDeclarations
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrValueDeclaration
import org.jetbrains.kotlin.ir.declarations.IrValueParameter
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrExpression
import org.jetbrains.kotlin.ir.expressions.IrExpressionBody
import org.jetbrains.kotlin.ir.expressions.IrFunctionExpression
import org.jetbrains.kotlin.ir.expressions.IrGetValue
import org.jetbrains.kotlin.ir.expressions.IrReturn
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.expressions.IrTypeOperator
import org.jetbrains.kotlin.ir.expressions.IrTypeOperatorCall
import org.jetbrains.kotlin.ir.expressions.IrWhen
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.IrStarProjection
import org.jetbrains.kotlin.ir.types.IrTypeProjection
import org.jetbrains.kotlin.ir.types.classFqName
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.resolveFakeOverride

internal fun IrFunction.isExpressionQuoteIntrinsic(): Boolean =
    name.asString() == "expr" && fqNameWhenAvailable?.asString() == "kotlin.clr.expr"

private class InvalidQuote(val node: IrElement, message: String) : RuntimeException(message)

internal fun BirEmitter.emitExpressionQuote(call: IrCall): BirExpression = try {
    fun fail(node: IrElement, detail: String): Nothing = throw InvalidQuote(node, detail)
    val lambda = regularArgs(call).singleOrNull() as? IrFunctionExpression
        ?: fail(call, "expr requires a literal lambda")
    if (lambda.origin != IrStatementOrigin.LAMBDA) fail(lambda, "expr requires a literal lambda")
    val fn = lambda.function
    val parameter = fn.parameters.singleOrNull()?.takeIf { it.kind == IrParameterKind.Regular }
        ?: fail(lambda, "expr requires one ordinary lambda parameter")
    if (fn.isSuspend) fail(lambda, "expr requires a non-suspend lambda")
    val root = when (val body = fn.body) {
        is IrExpressionBody -> body.expression
        is IrBlockBody -> (body.statements.singleOrNull() as? IrReturn)
            ?.takeIf { it.returnTargetSymbol == fn.symbol }?.value
        else -> null
    } ?: fail(lambda, "expr requires one result expression without statements")
    val resultType = call.typeArguments.getOrNull(1) ?: fail(call, "expr has no result type")
    val inputType = call.typeArguments.getOrNull(0) ?: fail(call, "expr has no input type")
    if (hasQuoteStar(inputType) || hasQuoteStar(resultType)) fail(call, "star projections are not supported in expr")
    val captures = ArrayList<BirQuoteCapture>()
    val captureIndices = IdentityHashMap<IrValueDeclaration, Int>()

    fun quoted(node: IrExpression, expected: IrType? = null): BirQuotedOperation {
        val actual = if (node is IrConst && node.value == null) expected ?: node.type else node.type
        if (hasQuoteStar(actual)) fail(node, "star projections are not supported in expr")
        val type = birType(actual)
        val span = sourcePoint(node)?.span
        fun binary(op: String, left: IrExpression, right: IrExpression) =
            BirQuotedOperation(type, span, binary = BirQuotedBinary(op, quoted(left), quoted(right)))
        return when (node) {
            is IrConst -> {
                val name = actual.classFqName?.asString()
                if (node.value != null && name !in quoteLiteralTypes)
                    fail(node, "this literal type is not supported in expr")
                if (node.value == null && (name == null || name == "kotlin.Nothing"))
                    fail(node, "a null literal in expr requires a concrete reference type")
                BirQuotedOperation(type, span, constant = if (node.value == null) BirLiteral.NullLiteral else constant(node).value)
            }
            is IrGetValue -> {
                val declaration = node.symbol.owner
                if (birType(declaration.type) != type)
                    fail(node, "a flow-narrowed local is not supported in expr")
                if (declaration === parameter) BirQuotedOperation(type, span, parameter = true)
                else {
                    val variable = declaration as? IrVariable
                    if (declaration !is IrValueParameter && variable == null)
                        fail(node, "expr can only capture ordinary locals and parameters")
                    val index = captureIndices.getOrPut(declaration) {
                        val cell = variable?.isVar == true
                        if (cell && !isRefCell(declaration)) fail(node, "mutable expr capture has no shared cell")
                        captures.add(BirQuoteCapture(
                            if (cell) readRefCellStorage(declaration) else expr(node), type, true.takeIf { cell }))
                        captures.lastIndex
                    }
                    BirQuotedOperation(type, span, capture = index)
                }
            }
            is IrTypeOperatorCall -> {
                if (node.operator != IrTypeOperator.IMPLICIT_CAST)
                    fail(node, "expr supports only implicit reference conversions")
                val child = quoted(node.argument, actual)
                if (child.type == type) child else BirQuotedOperation(type, span, upcast = child)
            }
            is IrWhen -> {
                val isAnd = when (node.origin) {
                    IrStatementOrigin.ANDAND -> true
                    IrStatementOrigin.OROR -> false
                    else -> fail(node, "only && and || conditional expressions are supported in expr")
                }
                val branches = node.branches
                if (branches.size != 2 || (branches[1].condition as? IrConst)?.value != true)
                    fail(node, "unrecognized short-circuit form in expr")
                val short = if (isAnd) branches[1].result else branches[0].result
                if ((short as? IrConst)?.value != !isAnd)
                    fail(node, "unrecognized short-circuit form in expr")
                binary(if (isAnd) "&&" else "||", branches[0].condition,
                    if (isAnd) branches[0].result else branches[1].result)
            }
            is IrCall -> {
                val target = node.symbol.owner
                val recv = dispatchReceiver(node)
                val args = regularArgs(node)
                fun sameNumeric(left: IrExpression, right: IrExpression): Boolean =
                    !left.type.isMarkedNullable() && !right.type.isMarkedNullable()
                        && left.type.classFqName?.asString() in quoteNumericTypes
                        && birType(left.type) == birType(right.type)
                val memberFqn = target.fqNameWhenAvailable?.asString()
                val arithmetic = quoteArithmetic[memberFqn]
                if (arithmetic != null && recv != null && args.size == 1 && sameNumeric(recv, args[0]))
                    return binary(arithmetic, recv, args[0])
                val comparison = quoteComparisons[memberFqn]
                if (comparison != null && recv == null && args.size == 2 && sameNumeric(args[0], args[1]))
                    return binary(comparison, args[0], args[1])
                if (memberFqn?.substringBeforeLast('.') in quoteNumericTypes)
                    fail(node, "unsupported numeric operation in expr: ${target.name.asString()}")
                val path = sourcePathOf(node)
				val selection = SelectedCallDeclarations.forCall(node, path)?.target
				val selectedView = selection?.declaration ?: target
				val original = selectedView.takeIf { it.isFakeOverride }?.resolveFakeOverride()
				val projection = selectedExternalMember(selectedView, original)
				val viewKey = nativeDeclarationKey(selectedView, "methodKey")
				val viewId = carriedDeclarationId(selectedView)
				val selected = projection?.first ?: original?.takeIf {
					(viewKey == null || viewKey == nativeDeclarationKey(it, "methodKey")) &&
					(viewId == null || viewId == carriedDeclarationId(it))
				} ?: selectedView
                val owner = selected.parent as? IrClass
                if (owner == null || !isExternalNetType(owner) || selected.isSuspend || visOf(selected) != "public"
                    || extensionReceiver(node) != null || node.superQualifierSymbol != null
                    || selected.parameters.any { it.kind == IrParameterKind.Context || it.varargElementType != null }
                    || args.size != regularParams(selected).size)
                    fail(node, "expr supports only public CLR calls with ordinary explicit arguments")
                val property = selected.correspondingPropertySymbol?.owner
                if (property != null && (selected !== property.getter || isClrField(property)
                    || isClrEventProperty(property) || args.isNotEmpty()))
                    fail(node, "expr requires a readable non-indexed CLR property")
                val name = property?.name?.asString() ?: selected.name.asString()
                val declaring = if (recv != null)
                    selectedMemberOwner(owner, recv.type, selection?.paths.orEmpty())
                    else ClrStaticOwners.at(path, node.endOffset, name, if (property == null) "call" else "get")
                        ?.let(::birType) ?: importedTypeHead(owner)!!
                val methodTypes = typeArguments(node).orEmpty()
                if (methodTypes.size != selected.typeParameters.size)
                    fail(node, "expr requires all CLR method type arguments")
                if (node.typeArguments.filterNotNull().any(::hasQuoteStar))
                    fail(node, "star projections are not supported in expr")
                val applied = callSiteSubstitutor(node, target)
				val methodKey = nativeDeclarationKey(selected, "methodKey")
				val declarationId = if (methodKey == null) carriedDeclarationId(selected) else null
				if (methodKey == null && declarationId == null)
					fail(node, "expr has no selected method declaration for $name")
                BirQuotedOperation(type, span, call = BirQuotedCall(
					owner = declaring, name = name, methodKey = methodKey, declarationId = declarationId,
					externalMember = projection?.second,
                    methodTypeArgs = methodTypes,
                    arguments = args.mapIndexed { index, arg ->
                        val formal = regularParams(target)[index].type
                        quoted(arg, applied?.substitute(formal) ?: formal)
                    },
                    property = true.takeIf { property != null },
                    receiver = recv?.let { quoted(it) }))
            }
            else -> fail(node, "this expression is not supported in expr")
        }
    }

    val tree = quoted(root, resultType)
    BirExpressionQuote(
        birType(call.type), birType(inputType), birType(resultType),
        parameter.name.asString(), tree, captures, sourcePoint(call)?.span)
} catch (failure: InvalidQuote) {
    unsupported(failure.node, "this expression tree", failure.message!!)
}

private fun hasQuoteStar(type: IrType): Boolean = (type as? IrSimpleType)?.arguments?.any {
    it is IrStarProjection || it is IrTypeProjection && hasQuoteStar(it.type)
} == true

private val quoteNumericTypes = setOf("kotlin.Int", "kotlin.Long", "kotlin.Float", "kotlin.Double")
private val quoteLiteralTypes = quoteNumericTypes + setOf("kotlin.Boolean", "kotlin.Char", "kotlin.String")
private val quoteArithmetic = quoteNumericTypes.flatMap { owner ->
    listOf("$owner.plus" to "+", "$owner.minus" to "-", "$owner.times" to "*")
}.toMap()
private val quoteComparisons = mapOf(
    "kotlin.internal.ir.less" to "<", "kotlin.internal.ir.lessOrEqual" to "<=",
    "kotlin.internal.ir.greater" to ">", "kotlin.internal.ir.greaterOrEqual" to ">=",
)
