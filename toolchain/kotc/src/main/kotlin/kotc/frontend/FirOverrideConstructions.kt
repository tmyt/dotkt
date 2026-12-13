@file:OptIn(org.jetbrains.kotlin.fir.symbols.SymbolInternals::class,
    org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package kotc.frontend

import org.jetbrains.kotlin.fir.backend.Fir2IrComponents
import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.declarations.*
import org.jetbrains.kotlin.fir.lazy.Fir2IrLazyClass
import org.jetbrains.kotlin.fir.lazy.Fir2IrLazyProperty
import org.jetbrains.kotlin.fir.lazy.Fir2IrLazySimpleFunction
import org.jetbrains.kotlin.fir.resolve.lookupSuperTypes
import org.jetbrains.kotlin.fir.resolve.substitution.ConeSubstitutor
import org.jetbrains.kotlin.fir.scopes.*
import org.jetbrains.kotlin.fir.scopes.impl.FirClassSubstitutionScope
import org.jetbrains.kotlin.fir.symbols.impl.FirCallableSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirNamedFunctionSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirPropertySymbol
import org.jetbrains.kotlin.fir.types.*
import org.jetbrains.kotlin.fir.unwrapSubstitutionOverrides
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.types.IrType

/** A CLR superinterface can inherit multiple constructions of a Kotlin generic declaration. FIR
 * selects the correct override in its substituted scope, whereas FIR2IR merges the fake symbols. */
internal class FirOverrideConstructions(private val components: Fir2IrComponents) {
    data class Entry(val declaration: IrSimpleFunction, val owner: IrType)
    private val repeated = mutableMapOf<FirClass, Set<ConeClassLikeType>>()
    private val selections = mutableMapOf<Pair<IrSimpleFunction, Boolean>, List<Entry>>()

    fun forMethod(fn: IrSimpleFunction): List<Entry> = selections.getOrPut(fn to false) { select(fn, inherited = false) }
    fun forInheritedView(fn: IrSimpleFunction): List<Entry> =
        selections.getOrPut(fn to true) { select(fn, inherited = true) }

    private fun select(fn: IrSimpleFunction, inherited: Boolean): List<Entry> {
        val property = fn.correspondingPropertySymbol?.owner
        val source = if (property == null) ((fn.metadata as? FirMetadataSource.Function)?.fir as? FirNamedFunction
            ?: (fn as? Fir2IrLazySimpleFunction)?.fir)?.symbol
        else ((property.metadata as? FirMetadataSource.Property)?.fir
            ?: (property as? Fir2IrLazyProperty)?.fir)?.symbol
        if (source == null || !source.fir.status.isOverride && !inherited) return emptyList()
        val parent = fn.parent as? IrClass ?: return emptyList()
        val owner = ((parent.metadata as? FirMetadataSource.Class)?.fir
            ?: (parent as? Fir2IrLazyClass)?.fir) ?: return emptyList()
        val session = owner.moduleData.session
        val constructions = repeated.getOrPut(owner) {
            lookupSuperTypes(owner, lookupInterfaces = true, deep = true, useSiteSession = session, substituteTypes = true)
                .filter { it.typeArguments.isNotEmpty() }.distinct().groupBy { it.lookupTag }
                .values.filter { it.size > 1 }.flatten().toSet()
        }
        if (constructions.isEmpty()) return emptyList()
        val scope = owner.unsubstitutedScope(session, components.scopeSession, false, FirResolvePhase.BODY_RESOLVE)
        val owningSymbols = linkedSetOf<FirCallableSymbol<*>>()
        // Lazy IR can store a declaration-site copy rather than the
        // exact symbol owned by the use-site scope's override graph.
        if (property == null) scope.processFunctionsByName(fn.name) {
            if (it === source || inherited &&
                    components.declarationStorage.getCachedIrFunctionSymbol(it.fir, owner.symbol.toLookupTag()) === fn.symbol)
                owningSymbols.add(it)
        } else scope.processPropertiesByName(property.name) {
            if (it is FirPropertySymbol && (it === source || inherited &&
                    components.declarationStorage.getCachedIrPropertySymbol(it.fir, owner.symbol.toLookupTag()) === property.symbol))
                owningSymbols.add(it)
        }
        val seen = mutableSetOf<Triple<FirCallableSymbol<*>, FirTypeScope, List<ConeSubstitutor>>>()
        val selected = mutableSetOf<Pair<FirCallableSymbol<*>, ConeKotlinType>>()
        fun visit(symbol: FirCallableSymbol<*>, at: FirTypeScope, outer: List<ConeSubstitutor>) {
            // A base scope substitutes into its immediate consumer, not all
            // the way into the original use site. Keep the intervening frames
            // when following the same declaration through different paths.
            val frame = (at as? FirClassSubstitutionScope)?.substitutor
            val frames = if (frame != null && frame !in outer) listOf(frame) + outer else outer
            if (!seen.add(Triple(symbol, at, frames))) return
            if (at is FirClassSubstitutionScope) {
                val original = symbol.unwrapSubstitutionOverrides()
                val applied = original.fir.dispatchReceiverType?.let { receiver ->
                    frames.fold<ConeSubstitutor, ConeKotlinType>(receiver) { type, substitution -> substitution.substituteOrSelf(type) }
                }
                if (applied != null && applied in constructions) selected += original to applied
            }
            when (symbol) {
                is FirNamedFunctionSymbol -> at.processDirectOverriddenFunctionsWithBaseScope(symbol) { next, nextScope ->
                    visit(next, nextScope, frames); ProcessorAction.NEXT
                }
                is FirPropertySymbol -> at.processDirectOverriddenPropertiesWithBaseScope(symbol) { next, nextScope ->
                    visit(next, nextScope, frames); ProcessorAction.NEXT
                }
                else -> Unit
            }
        }
        if (inherited) owningSymbols.forEach { visit(it, scope, emptyList()) }
        else visit(source, scope, emptyList())
        return selected.mapNotNull { (original, application) ->
            val declaration = when (original) {
                is FirNamedFunctionSymbol -> components.declarationStorage.getIrFunctionSymbol(original).owner as IrSimpleFunction
                is FirPropertySymbol -> (components.declarationStorage.getIrPropertySymbol(original).owner as? IrProperty)?.let {
                    if (property?.getter === fn) it.getter else it.setter
                }
                else -> null
            }
            declaration?.let { Entry(it, with(components.typeConverter) { application.toIrType() }) }
        }
    }
}
