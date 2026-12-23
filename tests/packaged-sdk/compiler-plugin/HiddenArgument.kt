package probe

import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.backend.common.lower.DeclarationIrBuilder
import org.jetbrains.kotlin.ir.builders.*
import org.jetbrains.kotlin.ir.builders.declarations.addValueParameter
import org.jetbrains.kotlin.ir.builders.declarations.buildFun
import org.jetbrains.kotlin.ir.builders.declarations.buildProperty
import org.jetbrains.kotlin.ir.declarations.*
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrExpression
import org.jetbrains.kotlin.ir.expressions.IrFunctionReference
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.expressions.IrTypeOperator
import org.jetbrains.kotlin.ir.util.hasAnnotation
import org.jetbrains.kotlin.ir.util.deepCopyWithSymbols
import org.jetbrains.kotlin.name.FqName
import org.jetbrains.kotlin.name.Name
import org.jetbrains.kotlin.ir.visitors.*

/** Change both sides of a cross-module call, after each module's frontend has finished. */
@OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)
fun lowerHiddenArgument(module: IrModuleFragment, context: IrPluginContext) {
    val marker = FqName("pluginprobe.api.Marker")
    val registrar = context.metadataDeclarationRegistrar
    val pluginId = "fixture.opaque"
    val payload = byteArrayOf(0, 127, -1, 42)
    fun target(fn: IrSimpleFunction) = fn.hasAnnotation(marker)
    fun addToken(fn: IrSimpleFunction) = fn.addValueParameter("extraToken", context.irBuiltIns.intType)
    fun lower(fn: IrSimpleFunction) {
        when (fn.name.asString()) {
            "erasedBinder" -> fn.typeParameters = emptyList()
            "reordered" -> fn.parameters = fn.parameters.reversed()
        }
        if (fn.name.asString() == "withCompositeLocal") {
            val body = (fn.body as IrBlockBody).statements
            val slot = body.removeAt(0) as IrVariable
            val call = body.first() as IrCall
            val argument = call.arguments.single()!!
            call.arguments[0] = DeclarationIrBuilder(context, fn.symbol).irComposite(resultType = argument.type) {
                +slot
                +argument
            }
        }
        if (target(fn)) {
            if (fn.name.asString() == "render" && fn.parent is IrFile)
                registrar.addCustomMetadataExtension(fn, pluginId, payload)
            val token = addToken(fn)
            fn.body = DeclarationIrBuilder(context, fn.symbol).irBlockBody { +irReturn(irGet(token)) }
            // The original declaration can survive even when a plugin drops its metadata.
            if (fn.parent is IrClass) fn.metadata = null
        } else {
            fn.transformChildrenVoid(object : IrElementTransformerVoid() {
                override fun visitConstructorCall(expression: IrConstructorCall): IrExpression {
                    expression.transformChildrenVoid(this)
                    val ctor = expression.symbol.owner
                    if ((ctor.parent as? IrClass)?.name?.asString() == "ReorderedConstructor") {
                        ctor.parameters = ctor.parameters.reversed()
                        val callback = expression.arguments[0]
                        expression.arguments[0] = expression.arguments[1]
                        expression.arguments[1] = callback
                    }
                    return expression
                }

                override fun visitFunctionReference(expression: IrFunctionReference): IrExpression {
                    expression.transformChildrenVoid(this)
                    if (fn.name.asString() == "nullableDispatch" && expression.symbol.owner.name.asString() == "echo")
                        expression.arguments[0] = DeclarationIrBuilder(context, fn.symbol).irGet(fn.parameters.single())
                    return expression
                }
                override fun visitCall(expression: IrCall): IrExpression {
                    expression.transformChildrenVoid(this)
                    val callee = expression.symbol.owner
                    if (callee.name.asString() == "reordered") {
                        callee.parameters = callee.parameters.reversed()
                        val block = expression.arguments[0]
                        expression.arguments[0] = expression.arguments[1]
                        expression.arguments[1] = block
                        return expression
                    }
                    if (fn.name.asString() == "nullableDispatch" && callee.name.asString() in setOf("echo", "get")
                        || fn.name.asString() == "nullableOrdinal" && callee.name.asString() == "<get-ordinal>") {
                        // Model a plugin which knows the value is present without refining its IR type.
                        expression.arguments[0] = DeclarationIrBuilder(context, fn.symbol).irGet(fn.parameters.single())
                        return expression
                    }
                    if (callee.name.asString() == "compositeDiscard") {
                        val builder = DeclarationIrBuilder(context, fn.symbol, expression.startOffset, expression.endOffset)
                        return builder.irComposite(resultType = expression.type) {
                            val unit = context.irBuiltIns.unitType
                            +typeOperator(unit, expression.arguments.single()!!, IrTypeOperator.IMPLICIT_COERCION_TO_UNIT, unit)
                        }
                    }
                    if (!target(callee)) return expression
                    if (callee.name.asString() == "render" && callee.parent !is IrClass)
                        check(registrar.getCustomMetadataExtension(callee, pluginId).contentEquals(payload))
                    if (callee.correspondingPropertySymbol == null)
                        check(callee.parameters.single { it.name.asString() == "content" }.type.hasAnnotation(marker))
                    val args = expression.arguments.toList()
                    if (callee.parameters.none { it.name.asString() == "extraToken" }) {
                        // fir2ir omits the receiver from a companion-extension call but leaves it
                        // in the deserialized stub. Rebuild the same physical signature as the producer.
                        if (callee.parameters.size == args.size + 1 &&
                            callee.parameters.first().kind == IrParameterKind.ExtensionReceiver)
                            callee.parameters = callee.parameters.drop(1)
                        addToken(callee)
                    }
                    val builder = DeclarationIrBuilder(context, fn.symbol, expression.startOffset, expression.endOffset)
                    return builder.irCall(expression.symbol).also { call ->
                        expression.typeArguments.forEachIndexed { i, type -> call.typeArguments[i] = type }
                        args.forEachIndexed { i, arg -> call.arguments[i] = arg }
                        // The consuming call must see the last value and execute the prefix.
                        call.arguments[args.size] = builder.irComposite(resultType = context.irBuiltIns.intType) {
                            val token = irTemporary(irComposite(origin = IrStatementOrigin.DEFAULT_VALUE,
                                resultType = context.irBuiltIns.intType) { +irInt(73) })
                            +irGet(token)
                        }
                    }
                }
            })
        }
    }
    fun visit(container: IrDeclarationContainer) {
        for (declaration in container.declarations) when (declaration) {
            is IrClass -> {
                val constructors = declaration.declarations.filterIsInstance<IrConstructor>()
                when (declaration.name.asString()) {
                    "ReorderedConstructor" -> constructors.single().let { it.parameters = it.parameters.reversed() }
                    "ClearedConstructor" -> constructors.single().metadata = null
                    "CopiedConstructor" -> constructors.single { !it.isPrimary }.metadata =
                        constructors.single { it.isPrimary }.metadata
                }
                visit(declaration)
            }
            is IrSimpleFunction -> lower(declaration)
            is IrProperty -> declaration.getter?.let { current ->
                val getter = if (target(current) && declaration.parent is IrClass && declaration.backingField == null) {
                    // Keep the property symbol, but replace the getter and drop the FIR metadata.
                    declaration.metadata = null
                    current.deepCopyWithSymbols(current.parent).also {
                        it.correspondingPropertySymbol = declaration.symbol
                        declaration.getter = it
                    }
                } else current
                lower(getter)
            }
        }
    }
    for (file in module.files) {
        val original = file.declarations.filterIsInstance<IrClass>().singleOrNull { it.name.asString() == "ClearedConstructor" }
        if (original != null) {
            // Helpers preceding the still-live original are not its TypeDef.
            for (i in 1..2) file.declarations.add(0, original.deepCopyWithSymbols(file).also {
                it.name = Name.identifier("PhysicalSibling$i")
                it.metadata = original.metadata
            })
            original.metadata = null
        }
        visit(file)
    }
    for (file in module.files) {
        val source = file.declarations.filterIsInstance<IrSimpleFunction>().firstOrNull(::target) ?: continue
        // Copying metadata onto a new IR helper must not give a second function the source signature.
        val helper = context.irFactory.buildFun {
            name = Name.identifier("physicalSibling")
            returnType = context.irBuiltIns.intType
        }.apply {
            parent = file
            metadata = source.metadata
            body = DeclarationIrBuilder(context, symbol).irBlockBody { +irReturn(irInt(0)) }
        }
        file.declarations += helper
        // Unlike the sibling above, this IR-only callable publishes its own FIR declaration.
        val published = context.irFactory.buildFun {
            name = Name.identifier("publishedAnswer")
            origin = IrDeclarationOrigin.GeneratedByPlugin(Key)
            returnType = context.irBuiltIns.intType
        }.apply {
            parent = file
            body = DeclarationIrBuilder(context, symbol).irBlockBody { +irReturn(irInt(42)) }
        }
        file.declarations += published
        registrar.registerFunctionAsMetadataVisible(published)
        val computed = context.irFactory.buildProperty {
            name = Name.identifier("publishedValue")
            origin = IrDeclarationOrigin.GeneratedByPlugin(Key)
        }.apply { parent = file }
        computed.getter = context.irFactory.buildFun {
            name = Name.special("<get-publishedValue>")
            origin = computed.origin
            returnType = context.irBuiltIns.intType
        }.apply {
            parent = file
            correspondingPropertySymbol = computed.symbol
            body = DeclarationIrBuilder(context, symbol).irBlockBody { +irReturn(irInt(41)) }
        }
        file.declarations += computed
        registrar.registerPropertyAsMetadataVisible(computed)
    }
}
