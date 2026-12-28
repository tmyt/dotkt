package kotc.backend

import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrPropertyReference
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.resolveFakeOverride
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.ir.visitors.acceptVoid

/** Direct field access cannot implement a lateinit check or invoke a delegate. */
internal fun BirEmitter.validateClrFieldAnnotations(file: IrFile) {
	file.acceptVoid(object : IrVisitorVoid() {
		override fun visitElement(element: IrElement) { element.acceptChildrenVoid(this) }
		override fun visitProperty(declaration: IrProperty) {
			if (!declaration.isFakeOverride && (declaration.isLateinit || declaration.isDelegated) && isClrField(declaration)) {
				hadError = true
				messageCollector?.report(CompilerMessageSeverity.ERROR,
					if (declaration.isLateinit) "@ClrField cannot be applied to a lateinit property; lateinit requires property accessors"
					else "@ClrField cannot be applied to a delegated property; delegation requires property accessors",
					locationOf(declaration))
			}
			declaration.acceptChildrenVoid(this)
		}
	})
}

/** Preserve the frontend-selected lexical initialization query before materializing an ordinary property reference. */
internal fun BirEmitter.lateinitInitializationQuery(call: IrCall): kotc.bir.BirLateinitIsInitialized? {
	val callee = call.symbol.owner
	val intrinsic = callee.correspondingPropertySymbol?.owner ?: return null
	if (intrinsic.fqNameWhenAvailable?.asString() != "kotlin.isInitialized" || intrinsic.getter !== callee)
		return null
	val reference = extensionReceiver(call) as? IrPropertyReference
		?: error("Frontend-validated lateinit initialization query has no property literal")
	val selectedGetter = reference.getter?.owner ?: reference.symbol.owner.getter
		?: error("Frontend-validated lateinit initialization query has no getter declaration")
	val declaration = if (selectedGetter.isFakeOverride)
		selectedGetter.resolveFakeOverride() ?: selectedGetter else selectedGetter
	val receiver = propRefDispatchReceiver(reference)
	val owner = declaration.parent as? IrClass
	val ownerType = if (owner == null || receiver == null) null else ownerSpec(owner, receiver.type)
	val value = receiver?.let { expr(it) }
	return kotc.bir.BirLateinitIsInitialized(declarationId(declaration), ownerType, value)
}
