@file:OptIn(org.jetbrains.kotlin.compiler.plugin.ExperimentalCompilerApi::class,
    org.jetbrains.kotlin.fir.extensions.ExperimentalTopLevelDeclarationsGenerationApi::class,
    org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package probe

import org.jetbrains.kotlin.GeneratedDeclarationKey
import org.jetbrains.kotlin.backend.common.extensions.IrGenerationExtension
import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.backend.common.lower.DeclarationIrBuilder
import org.jetbrains.kotlin.compiler.plugin.*
import org.jetbrains.kotlin.config.AnalysisFlags
import org.jetbrains.kotlin.config.CompilerConfiguration
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.jetbrains.kotlin.config.languageVersionSettings
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.DescriptorVisibilities
import org.jetbrains.kotlin.fir.FirSession
import org.jetbrains.kotlin.fir.extensions.*
import org.jetbrains.kotlin.fir.extensions.predicate.LookupPredicate
import org.jetbrains.kotlin.fir.plugin.createMemberFunction
import org.jetbrains.kotlin.fir.plugin.createTopLevelClass
import org.jetbrains.kotlin.fir.symbols.impl.FirClassSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirNamedFunctionSymbol
import org.jetbrains.kotlin.ir.builders.*
import org.jetbrains.kotlin.ir.declarations.*
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.builders.declarations.addTypeParameter
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrFunctionExpression
import org.jetbrains.kotlin.ir.types.classOrNull
import org.jetbrains.kotlin.ir.types.defaultType
import org.jetbrains.kotlin.ir.types.typeWith
import org.jetbrains.kotlin.ir.visitors.*
import org.jetbrains.kotlin.name.*
import org.jetbrains.kotlin.progress.CompilationCanceledException
import java.util.concurrent.CancellationException

private const val PLUGIN = "dotkt.fixture"
private val answer = CompilerConfigurationKey<List<String>>("fixture answer parts")
private val fault = CompilerConfigurationKey<String>("fixture fault")
private val optionCompilationMode = CompilerConfigurationKey<Boolean>("fixture option compilation mode")
private val functionName = Name.identifier("generatedAnswer")
private val owner = ClassId.topLevel(FqName("fixture.Receiver"))
private val generatedBox = ClassId.topLevel(FqName("pluginprobe.api.CompositeBox"))
private val generateBox = LookupPredicate.create { annotated(FqName("pluginprobe.api.GenerateBox")) }
internal object Key : GeneratedDeclarationKey()

class Options : CommandLineProcessor {
    override val pluginId = PLUGIN
    override val pluginOptions = listOf(
        CliOption("answer", "text", "value returned by generated code", required = true, allowMultipleOccurrences = true),
        CliOption("fault", "cancel|invalid-ir", "abort the worker fixture", required = false),
    )
    override fun processOption(option: AbstractCliOption, value: String, configuration: CompilerConfiguration) {
        if (option.optionName == "fault") {
            configuration.put(fault, value)
            return
        }
        configuration.put(optionCompilationMode, configuration.languageVersionSettings.getFlag(AnalysisFlags.metadataCompilation))
        configuration.appendList(answer, value)
    }
}

private class Declarations(session: FirSession) : FirDeclarationGenerationExtension(session) {
    override fun FirDeclarationPredicateRegistrar.registerPredicates() = register(generateBox)

    override fun getTopLevelClassIds(): Set<ClassId> =
        if (session.predicateBasedProvider.getSymbolsByPredicate(generateBox).isNotEmpty()) setOf(generatedBox) else emptySet()

    override fun generateTopLevelClassLikeDeclaration(classId: ClassId) =
        if (classId == generatedBox) createTopLevelClass(classId, Key, ClassKind.INTERFACE).symbol else null

    override fun getCallableNamesForClass(classSymbol: FirClassSymbol<*>, context: MemberGenerationContext) =
        if (classSymbol.classId == owner) setOf(functionName) else emptySet()

    override fun generateFunctions(callableId: CallableId, context: MemberGenerationContext?): List<FirNamedFunctionSymbol> {
        if (context == null || callableId.classId != owner || callableId.callableName != functionName) return emptyList()
        return listOf(createMemberFunction(context.owner, Key, functionName, session.builtinTypes.stringType.coneType).symbol)
    }
}

class Registrar : CompilerPluginRegistrar() {
    override val pluginId = PLUGIN
    override val supportsK2 = true
    override fun ExtensionStorage.registerExtensions(configuration: CompilerConfiguration) {
        check(configuration.getNotNull(optionCompilationMode) == configuration.languageVersionSettings.getFlag(AnalysisFlags.metadataCompilation))
        val text = configuration.getNotNull(answer).joinToString("|")
        val failure = configuration.get(fault)
        FirExtensionRegistrar.registerExtension(object : FirExtensionRegistrar() {
            override fun ExtensionRegistrarContext.configurePlugin() { +::Declarations }
        })
        IrGenerationExtension.registerExtension(object : IrGenerationExtension {
            override fun generate(moduleFragment: IrModuleFragment, pluginContext: IrPluginContext) {
                when (failure) {
                    // FIR2IR propagates platform cancellation exceptions without wrapping them. The CLI
                    // treats a wrapper with this cause as canceled and returns OK without a final artifact.
                    "cancel" -> throw CancellationException("fixture").apply { initCause(CompilationCanceledException()) }
                    "invalid-ir" -> {
                        // One IR declaration node cannot appear twice in the same tree.
                        val declarations = moduleFragment.files.first().declarations
                        declarations += declarations.first()
                        return
                    }
                }
                println("dotkt fixture IR pass pid=${ProcessHandle.current().pid()}")
                lowerHiddenArgument(moduleFragment, pluginContext)
                for (file in moduleFragment.files) for (klass in file.declarations.filterIsInstance<IrClass>())
                    for (fn in klass.declarations.filterIsInstance<IrSimpleFunction>()) {
                        if ((fn.origin as? IrDeclarationOrigin.GeneratedByPlugin)?.pluginKey != Key) continue
                        fn.body = DeclarationIrBuilder(pluginContext, fn.symbol).irBlockBody { +irReturn(irString(text)) }
                    }
                // Replace a source call without moving its debug span. The cached FIR
                // qualifier at that span belongs to Leaf.Method, not Middle.Method.
                // Model plugins that supply class arguments only on the constructed result type.
                moduleFragment.acceptChildrenVoid(object : IrVisitorVoid() {
                    override fun visitElement(element: IrElement) = element.acceptChildrenVoid(this)
                    override fun visitConstructorCall(expression: IrConstructorCall) {
                        expression.typeArguments.fill(null)
                        expression.acceptChildrenVoid(this)
                    }
                })
                val top = moduleFragment.files.flatMap { it.declarations.filterIsInstance<IrSimpleFunction>() }
                // A hoisted function value has a closed type, but its lambda implementation
                // has its own T : List<String>, also used by the call in its body.
                top.singleOrNull { it.name.asString() == "shared" }?.let { shared ->
                    shared.acceptChildrenVoid(object : IrVisitorVoid() {
                        override fun visitElement(element: IrElement) = element.acceptChildrenVoid(this)
                        override fun visitFunctionExpression(expression: IrFunctionExpression) {
                            val fn = expression.function
                            val list = pluginContext.irBuiltIns.listClass
                            val t = fn.addTypeParameter("T", list.typeWith(pluginContext.irBuiltIns.stringType))
                            val input = list.typeWith(t.defaultType)
                            fn.parameters.single().type = input
                            fn.body!!.acceptChildrenVoid(object : IrVisitorVoid() {
                                override fun visitElement(element: IrElement) = element.acceptChildrenVoid(this)
                                override fun visitCall(expression: IrCall) {
                                    expression.typeArguments[0] = t.defaultType
                                    expression.arguments.single()!!.type = input
                                }
                            })
                        }
                    })
                }
                // Model a plugin factory that emits a fresh unbounded T even
                // though its result still contains the constrained Bounded<T, U>.
                top.singleOrNull { it.name.asString() == "makeBounded" }?.let { factory ->
                    factory.origin = IrDeclarationOrigin.GeneratedByPlugin(Key)
                    factory.typeParameters.last().superTypes = listOf(pluginContext.irBuiltIns.anyNType)
                }
                val original = top.singleOrNull { it.name.asString() == "original" } ?: return
                fun checkConstant(id: ClassId, expected: Int, internal: Boolean = true) {
                    val codes = checkNotNull(pluginContext.referenceClass(id)) { "Missing $id" }.owner
                    if (internal) check(codes.visibility == DescriptorVisibilities.INTERNAL)
                    val version = codes.declarations.filterIsInstance<IrProperty>().single { it.name.asString() == "version" }
                    check(version.isConst && (version.backingField?.initializer?.expression as? IrConst)?.value == expected)
                }
                val group = ClassId.topLevel(FqName("pluginprobe.api.CodeGroup"))
                val declaration = checkNotNull(pluginContext.referenceClass(group)).owner
                check(declaration.superTypes.any { it.classOrNull?.owner?.name?.asString() == "Versioned" })
                check(declaration.sealedSubclasses.any { it.owner.name.asString() == "InternalCodes" })
                checkConstant(ClassId.topLevel(FqName("pluginprobe.api.InternalCodes")), 43)
                checkConstant(ClassId.topLevel(FqName("pluginprobe.api.Tag")).createNestedClassId(Name.identifier("NestedCodes")), 44)
                checkConstant(group.createNestedClassId(Name.identifier("Companion")), 45, internal = false)
                fun method(function: IrSimpleFunction): IrCall {
                    lateinit var call: IrCall
                    function.acceptVoid(object : IrVisitorVoid() {
                        override fun visitElement(element: IrElement) = element.acceptChildrenVoid(this)
                        override fun visitCall(expression: IrCall) {
                            if (expression.symbol.owner.name.asString() == "Method") call = expression
                            expression.acceptChildrenVoid(this)
                        }
                    })
                    return call
                }
                val from = method(original)
                val to = method(top.single { it.name.asString() == "replacement" })
                original.body = DeclarationIrBuilder(pluginContext, original.symbol, from.startOffset, from.endOffset)
                    .irBlockBody { +irReturn(irCall(to.symbol)) }
            }
        })
    }
}
