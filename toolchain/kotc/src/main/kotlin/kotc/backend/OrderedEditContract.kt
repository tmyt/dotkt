package kotc.backend

import org.jetbrains.kotlin.KtRealPsiSourceElement
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.jetbrains.kotlin.fir.declarations.FirNamedFunction
import org.jetbrains.kotlin.fir.expressions.FirAnonymousFunctionExpression
import org.jetbrains.kotlin.fir.expressions.FirFunctionCall
import org.jetbrains.kotlin.fir.expressions.FirLiteralExpression
import org.jetbrains.kotlin.fir.expressions.FirNamedArgumentExpression
import org.jetbrains.kotlin.fir.expressions.FirQualifiedAccessExpression
import org.jetbrains.kotlin.fir.expressions.FirResolvedQualifier
import org.jetbrains.kotlin.fir.expressions.FirThisReceiverExpression
import org.jetbrains.kotlin.fir.expressions.impl.FirResolvedArgumentList
import org.jetbrains.kotlin.fir.references.FirResolvedNamedReference
import org.jetbrains.kotlin.fir.symbols.SymbolInternals
import org.jetbrains.kotlin.fir.symbols.impl.FirRegularClassSymbol
import org.jetbrains.kotlin.psi.KtCallExpression
import org.jetbrains.kotlin.psi.KtFile
import org.jetbrains.kotlin.psi.KtFunctionLiteral
import org.jetbrains.kotlin.psi.KtLambdaExpression
import org.jetbrains.kotlin.psi.KtLiteralStringTemplateEntry
import org.jetbrains.kotlin.psi.KtObjectDeclaration
import org.jetbrains.kotlin.psi.KtStringTemplateExpression
import java.io.File

internal val orderedEditContractKey = CompilerConfigurationKey<OrderedEditContract>("DotKt ordered edit contract")

/** Bind names only in the adapter-selected file, then follow the FIR symbols at use sites. */
internal class OrderedEditContract private constructor(
	val source: String, val regionName: String, val entryName: String,
) {
	companion object {
		fun parse(file: File, value: String): OrderedEditContract {
			val descriptions = value.split(':')
			require(descriptions.size == 3 && descriptions[0] == "1" &&
				descriptions.drop(1).all { it.isNotBlank() } && descriptions[1] != descriptions[2]) {
				"Invalid adapter ordered edit contract"
			}
			return OrderedEditContract(pathOf(file), descriptions[1], descriptions[2])
		}

		fun pathOf(file: File): String = file.absoluteFile.normalize().invariantSeparatorsPath
	}
}

internal data class OrderedEditMemberSyntax(val key: String, val target: KtObjectDeclaration)
internal data class OrderedEditRegistration(val lambda: KtFunctionLiteral, val members: List<OrderedEditMemberSyntax>?)

@OptIn(SymbolInternals::class)
internal class OrderedEditBindings(contract: OrderedEditContract, declarations: List<FirNamedFunction>) {
	private val region: FirNamedFunction
	private val entry: FirNamedFunction

	init {
		val declarationsInSource = declarations.filter { declaration ->
			val file = ((declaration.source as? KtRealPsiSourceElement)?.psi?.containingFile as? KtFile)
			file != null && OrderedEditContract.pathOf(File(file.virtualFilePath)) == contract.source
		}
		fun binding(name: String) = declarationsInSource.single {
			it.symbol.callableId.asSingleFqName().asString() == name
		}
		region = binding(contract.regionName)
		entry = binding(contract.entryName)
		require(region.valueParameters.size == 1 && entry.valueParameters.size == 2) {
			"Invalid ordered edit declaration parameters"
		}
	}

	private fun selected(call: FirQualifiedAccessExpression) =
		(call.calleeReference as? FirResolvedNamedReference)?.resolvedSymbol

	fun usesRegion(access: FirQualifiedAccessExpression) = selected(access) === region.symbol

	fun registration(call: FirFunctionCall,
		calls: Map<KtCallExpression, FirFunctionCall?>): OrderedEditRegistration? {
		if (!usesRegion(call)) return null
		val arguments = (call.argumentList as? FirResolvedArgumentList)?.mapping
		val argument = arguments?.entries?.singleOrNull()?.takeIf { it.value === region.valueParameters.single() }?.key
		val block = ((argument as? FirNamedArgumentExpression)?.expression ?: argument)
			as? FirAnonymousFunctionExpression ?: return null
		val lambda = when (val psi = (block.anonymousFunction.source as? KtRealPsiSourceElement)?.psi) {
			is KtLambdaExpression -> psi.functionLiteral
			is KtFunctionLiteral -> psi
			else -> return null
		}
		val statements = lambda.bodyExpression?.statements
		fun member(statement: KtCallExpression): OrderedEditMemberSyntax? {
			val selectedCall = calls[statement] ?: return null
			if (selected(selectedCall) !== entry.symbol) return null
			val receiver = selectedCall.dispatchReceiver as? FirThisReceiverExpression ?: return null
			if (receiver.calleeReference.boundSymbol !== block.anonymousFunction.receiverParameter?.symbol) return null
			if (statement.lambdaArguments.isNotEmpty() || statement.valueArguments.size != 2 ||
				statement.valueArguments.any { it.isNamed() || it.getSpreadElement() != null }) return null
			val literal = statement.valueArguments.first().getArgumentExpression() as? KtStringTemplateExpression ?: return null
			if (literal.entries.singleOrNull() !is KtLiteralStringTemplateEntry) return null
			val args = (selectedCall.argumentList as? FirResolvedArgumentList)?.mapping ?: return null
			val key = args.entries.singleOrNull { it.value === entry.valueParameters[0] }?.key as? FirLiteralExpression ?: return null
			val text = key.value as? String ?: return null
			val target = args.entries.singleOrNull { it.value === entry.valueParameters[1] }?.key as? FirResolvedQualifier ?: return null
			val declaration = (target.qualifierSymbol as? FirRegularClassSymbol)?.fir ?: return null
			val objectPsi = (declaration.source as? KtRealPsiSourceElement)?.psi as? KtObjectDeclaration ?: return null
			if (objectPsi.parent !is KtFile) return null
			return OrderedEditMemberSyntax(text, objectPsi)
		}
		val entries = statements?.mapNotNull { (it as? KtCallExpression)?.let(::member) }
			?.takeIf { it.size == statements.size }
		return OrderedEditRegistration(lambda, entries)
	}
}
