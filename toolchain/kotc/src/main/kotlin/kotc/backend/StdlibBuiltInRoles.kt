package kotc.backend

import org.jetbrains.kotlin.builtins.UnsignedType
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.ir.InternalSymbolFinderAPI
import org.jetbrains.kotlin.ir.declarations.IrDeclaration
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.symbols.IrClassSymbol
import org.jetbrains.kotlin.ir.symbols.IrSimpleFunctionSymbol
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.name.CallableId
import org.jetbrains.kotlin.name.StandardClassIds
import org.jetbrains.kotlin.resolve.ArrayFqNames

/** The standard Kotlin declarations selected for this stdlib source compilation, never its uses. */
internal class StdlibBuiltInRoles private constructor(
	val classifiers: Map<IrClassSymbol, String>,
	val arrayFactories: Set<IrSimpleFunctionSymbol>,
	val unsignedArrays: Set<IrClassSymbol>,
) {
	companion object {
		@OptIn(InternalSymbolFinderAPI::class, UnsafeDuringIrConstructionAPI::class)
		fun select(result: Fir2IrActualizedResult): StdlibBuiltInRoles {
			val files = result.irModuleFragment.files.toSet()
			val builtIns = result.irBuiltIns
			val finder = builtIns.symbolFinder
			val actual = result.irActualizedResult?.expectActualMap?.symbolMap.orEmpty()

			fun isSource(declaration: IrDeclaration): Boolean {
				val file = declaration.parent as? IrFile ?: return false
				return file in files && declaration in file.declarations && declaration.origin == IrDeclarationOrigin.DEFINED
			}

			fun sourceClass(symbol: IrClassSymbol?, label: Any): IrClassSymbol {
				val selected = checkNotNull(symbol) { "Missing compiler stdlib classifier '$label'" }
				val owner = (actual[selected] ?: selected) as IrClassSymbol
				check(isSource(owner.owner)) { "Compiler stdlib classifier '$label' is not an emitted source declaration" }
				return owner
			}

			val sequence = sourceClass(finder.findClass(StandardClassIds.Sequence), StandardClassIds.Sequence)
			val unsigned = listOf(
				Triple(UnsignedType.UBYTE, builtIns.ubyteClass, "ubyte"),
				Triple(UnsignedType.USHORT, builtIns.ushortClass, "ushort"),
				Triple(UnsignedType.UINT, builtIns.uintClass, "uint"),
				Triple(UnsignedType.ULONG, builtIns.ulongClass, "ulong"),
			)
			val classifiers = mutableMapOf(sequence to "sequence")
			val factories = mutableSetOf<IrSimpleFunctionSymbol>()
			val unsignedArrays = mutableSetOf<IrClassSymbol>()
			for ((kind, symbol, role) in unsigned) {
				val element = sourceClass(symbol, kind.classId)
				val array = sourceClass(builtIns.unsignedTypesToUnsignedArrays[kind], kind.arrayClassId)
				check(classifiers.put(element, role) == null) { "Multiple compiler stdlib roles for '${kind.classId}'" }
				check(classifiers.put(array, role + "Array") == null) { "Multiple compiler stdlib roles for '${kind.arrayClassId}'" }
				unsignedArrays.add(array)

				val name = ArrayFqNames.UNSIGNED_TYPE_TO_ARRAY.getValue(kind.classId.asSingleFqName())
				val id = CallableId(StandardClassIds.BASE_KOTLIN_PACKAGE, name)
				val candidates = finder.findFunctions(id).map { (actual[it] ?: it) as IrSimpleFunctionSymbol }.distinct().filter {
					val fn = it.owner
					val parameter = fn.parameters.singleOrNull()
					isSource(fn) && fn.typeParameters.isEmpty() && fn.returnType.isExactTypeOf(array) &&
						parameter?.kind == IrParameterKind.Regular && parameter.varargElementType.isExactTypeOf(element)
				}
				val factory = checkNotNull(candidates.singleOrNull()) {
					"Expected exactly one compiler stdlib source factory '$id', found ${candidates.size}"
				}
				check(factories.add(factory)) { "Multiple compiler stdlib array roles for '$id'" }
			}
			return StdlibBuiltInRoles(classifiers, factories, unsignedArrays)
		}

		// IrSimpleType.equals can equate classifiers by FqName, even across modules.
		private fun IrType?.isExactTypeOf(symbol: IrClassSymbol): Boolean =
			this is IrSimpleType && classifier === symbol && arguments.isEmpty() && !isMarkedNullable()
	}
}
