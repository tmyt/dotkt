package kotc.backend

import org.jetbrains.kotlin.ir.declarations.IrDeclaration
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrValueParameter
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.typeWith

/** Since 2.5 both source and lazy IR keep the associated class separate from invocation parameters. */
@OptIn(UnsafeDuringIrConstructionAPI::class)
private fun IrDeclaration.associatedClass() = when (this) {
	is IrProperty -> (getter ?: setter)?.companionExtensionClass
	is IrSimpleFunction -> companionExtensionClass
	else -> null
}

internal fun isCompanionExtensionCallee(decl: IrDeclaration): Boolean = decl.associatedClass() != null

internal fun extensionReceiverParam(fn: IrFunction): IrValueParameter? =
	fn.parameters.firstOrNull { it.kind == IrParameterKind.ExtensionReceiver }

internal fun companionExtensionReceiverType(decl: IrDeclaration): IrType? =
	decl.associatedClass()?.typeWith(emptyList<IrType>())
