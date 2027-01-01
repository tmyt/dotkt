@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package kotc.bir

import kotc.backend.BirEmitter
import kotc.backend.DefaultTypeFrame
import kotc.backend.LiftedClassFrame
import kotc.backend.clrExternalOwner
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.ir.builders.declarations.addValueParameter
import org.jetbrains.kotlin.ir.builders.declarations.addGetter
import org.jetbrains.kotlin.ir.builders.declarations.addSetter
import org.jetbrains.kotlin.ir.builders.declarations.buildClass
import org.jetbrains.kotlin.ir.builders.declarations.buildConstructor
import org.jetbrains.kotlin.ir.builders.declarations.buildFun
import org.jetbrains.kotlin.ir.builders.declarations.buildProperty
import org.jetbrains.kotlin.ir.builders.declarations.buildReceiverParameter
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrDeclarationParent
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrTypeParameter
import org.jetbrains.kotlin.ir.declarations.impl.IrExternalPackageFragmentImpl
import org.jetbrains.kotlin.ir.declarations.impl.IrFactoryImpl
import org.jetbrains.kotlin.ir.declarations.impl.IrModuleFragmentImpl
import org.jetbrains.kotlin.ir.expressions.impl.IrConstImpl
import org.jetbrains.kotlin.ir.expressions.impl.IrAnnotationImpl
import org.jetbrains.kotlin.ir.expressions.impl.fromSymbolOwner
import org.jetbrains.kotlin.ir.symbols.impl.IrExternalPackageFragmentSymbolImpl
import org.jetbrains.kotlin.ir.symbols.impl.IrTypeParameterSymbolImpl
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.types.defaultType
import org.jetbrains.kotlin.ir.types.typeWith
import org.jetbrains.kotlin.ir.util.createThisReceiverParameter
import org.jetbrains.kotlin.name.FqName
import org.jetbrains.kotlin.name.Name
import org.jetbrains.kotlin.types.Variance
import org.jetbrains.kotlin.types.error.ErrorUtils
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertSame
import kotlin.test.assertNotEquals
import kotlin.test.assertTrue

class DeclarationIdentityTest {
    private val testModule = IrModuleFragmentImpl(ErrorUtils.errorModule)
    private fun fragment(name: FqName) =
        IrExternalPackageFragmentImpl(IrExternalPackageFragmentSymbolImpl(), name, testModule)

    private val pkg = fragment(FqName("identitytest"))

    private fun owner(name: String, parent: IrDeclarationParent = pkg, inner: Boolean = false): IrClass =
        IrFactoryImpl.buildClass {
            this.name = Name.identifier(name)
            kind = ClassKind.CLASS
            isInner = inner
        }.apply { this.parent = parent }

    private fun parameter(parent: IrDeclarationParent, name: String, index: Int): IrTypeParameter =
        IrFactoryImpl.createTypeParameter(0, 1, IrDeclarationOrigin.DEFINED,
            Name.identifier(name), IrTypeParameterSymbolImpl(), Variance.INVARIANT, index, false).apply {
            this.parent = parent
            superTypes = emptyList()
        }

    @Test
    fun carriedMethodAndPropertyAccessorIdentitiesRemainAuthoritative() {
        val container = owner("Container")
        val t = parameter(container, "T", 0)
        container.typeParameters = listOf(t)
        container.createThisReceiverParameter()
        val kotlinPkg = fragment(FqName("kotlin"))
        val stringType = owner("String", kotlinPkg).symbol.typeWith()
        val unitType = owner("Unit", kotlinPkg).symbol.typeWith()
        fun carrier(name: String, first: String, second: String): IrAnnotationImpl {
            val annotationOwner = owner(name,
                fragment(FqName("kotlin.clr")))
            annotationOwner.kind = ClassKind.ANNOTATION_CLASS
            val annotationType = annotationOwner.symbol.typeWith()
            val constructor = IrFactoryImpl.buildConstructor { returnType = annotationType }.apply {
                parent = annotationOwner
                addValueParameter("first", stringType)
                addValueParameter("second", stringType)
            }
            return IrAnnotationImpl.fromSymbolOwner(0, 1, annotationType, constructor.symbol).apply {
                arguments[0] = IrConstImpl.string(0, 1, stringType, first)
                arguments[1] = IrConstImpl.string(0, 1, stringType, second)
            }
        }
        val method = IrFactoryImpl.buildFun { name = Name.identifier("read"); returnType = t.defaultType }.apply {
            parent = container
        }
        val property = IrFactoryImpl.buildProperty { name = Name.identifier("value"); isVar = true }.apply {
            parent = container
        }
        val getter = property.addGetter { returnType = t.defaultType }
        val setter = property.addSetter { returnType = unitType }.apply { addValueParameter("value", t.defaultType) }
        fun emitterFor(sourceFragments: Set<IrExternalPackageFragmentImpl> = emptySet()) =
            BirEmitter(sourceFragments = sourceFragments).apply {
                importedBinding = { target, role ->
                    when {
                        target === property -> if (role == "dotkt.mutator") "carried-setter" else "carried-getter"
                        target is org.jetbrains.kotlin.ir.declarations.IrSimpleFunction && target.name == method.name -> "carried-method"
                        else -> "imported-top-level"
                    }.encodeToByteArray()
                }
            }
        for ((declaration, expected) in listOf(method to "carried-method", getter to "carried-getter", setter to "carried-setter")) {
            val emitter = emitterFor()
            emitter.typeArgSubst[t] = TypeNode.Fqn("identitytest.CallerOnly")
            emitter.liftedTypeArgSubst[container to 0] = TypeNode.Tv("method", 7)
            val defaults = DefaultTypeFrame(values = { stringType })
            emitter.defaultTypeFrame = defaults
            assertEquals(expected, emitter.declarationId(declaration))
            assertEquals(TypeNode.Fqn("identitytest.CallerOnly"), emitter.typeArgSubst[t])
            assertEquals(TypeNode.Tv("method", 7), emitter.liftedTypeArgSubst[container to 0])
            assertSame(defaults, emitter.defaultTypeFrame)
            val source = emitterFor(sourceFragments = setOf(pkg))
            val own = source.declarationId(declaration)
            assertNotEquals(expected, own)
            assertEquals(own, source.declarationIdForPhysicalAllocation(declaration))
        }
        val sourcePkg = fragment(pkg.packageFqName)
        fun generatedOverride(name: String) = IrFactoryImpl.buildFun { this.name = method.name; returnType = stringType }.apply {
            parent = owner(name, sourcePkg).apply {
                superTypes = listOf(container.symbol.typeWith(stringType))
                createThisReceiverParameter()
            }
            overriddenSymbols = listOf(method.symbol)
        }
        val source = emitterFor(sourceFragments = setOf(sourcePkg))
        val copied = IrFactoryImpl.buildFun { name = Name.identifier("copied"); returnType = stringType }.apply {
            parent = sourcePkg
            annotations = listOf(carrier("ClrExternal", "Host", "Host"))
        }
        assertEquals(source.declarationId(copied), source.declarationIdForPhysicalAllocation(copied))
        assertEquals(null, source.clrExternalOwner(copied))
        val first = generatedOverride("First")
        val second = generatedOverride("Second")
        assertEquals("carried-method", source.declarationIdForPhysicalAllocation(method))
        assertNotEquals(source.declarationId(first), source.declarationId(second))
        assertEquals(source.declarationId(first), source.declarationIdForPhysicalAllocation(first))
        method.isFakeOverride = true
        // A fake override does not own the plugin data copied from its overridden declaration.
        val inherited = emitterFor(sourceFragments = setOf(pkg))
        assertEquals(null, inherited.carriedDeclarationId(method))
        assertNotEquals("carried-method", inherited.declarationId(method))
        val materialized = IrFactoryImpl.buildFun {
            name = method.name; returnType = stringType; origin = IrDeclarationOrigin.FAKE_OVERRIDE
        }.apply { parent = first.parent; isFakeOverride = false }
        assertEquals("carried-method", source.declarationId(materialized))
        materialized.modality = Modality.ABSTRACT
        val dispatch = materialized.buildReceiverParameter {
            type = container.symbol.typeWith(stringType)
        }
        materialized.parameters = listOf(dispatch)
        val producerId = requireNotNull(emitterFor(sourceFragments = setOf(sourcePkg)).declarationIdForPhysicalAllocation(materialized))
        assertNotEquals("carried-method", producerId)
        materialized.isFakeOverride = true
        dispatch.type = (materialized.parent as IrClass).symbol.typeWith()
        assertEquals(producerId, emitterFor(setOf(sourcePkg)).declarationIdForPhysicalAllocation(materialized))
        method.modality = Modality.ABSTRACT
        val ownObligation = emitterFor(setOf(pkg)).declarationId(method)
        assertNotEquals("carried-method", ownObligation)
        val caller = emitterFor(setOf(pkg)).apply { typeArgSubst[t] = TypeNode.Fqn("identitytest.CallerOnly") }
        assertEquals(ownObligation, caller.declarationIdForPhysicalAllocation(method))
    }

    @Test
    fun sourceDeclarationIdentityIsRelativeToItsProducingModule() {
        val parent = owner("Shared")
        val declaration = IrFactoryImpl.buildFun {
            name = Name.identifier("value")
            returnType = parent.symbol.typeWith()
        }.apply { this.parent = parent }
        val fragments = setOf(pkg)
        fun id(module: String) = BirEmitter(sourceFragments = fragments, declarationModule = module).declarationId(declaration)

        assertEquals(id("LibraryA"), id("LibraryA"))
        assertNotEquals(id("LibraryA"), id("LibraryB"))
        assertNotEquals(id("LibraryA"), BirEmitter().declarationId(declaration))
        assertEquals(BirEmitter().declarationId(declaration),
            BirEmitter(declarationModule = "UnrelatedConsumer").declarationId(declaration))
    }

    @Test
    fun liftedDeclarationIdentityIsRelativeToItsProducingModule() {
        fun id(module: String?, source: String = "identitytest|Shared.kt|0", ordinal: Int = 0) =
            BirEmitter(declarationModule = module).liftedDeclarationIdentity(source, ordinal)

        assertEquals(id("LibraryA"), id("LibraryA"))
        assertNotEquals(id("LibraryA"), id("LibraryB"))
        assertNotEquals(id(null), id("stdlib"))
        assertNotEquals(id("LibraryA"), id("LibraryA", ordinal = 1))
        assertNotEquals(id("a|b", "F"), id("a", "b|F"))
        assertTrue(id("Producer|clr-physical-only").matches(Regex("dotkt-lifted-v1:[0-9a-f]{64}")))
    }

    @Test
    fun ownerAndOrderedSignatureStillDistinguishDeclarations() {
        val first = owner("First")
        val second = owner("Second")
        fun declaration(parent: IrClass, reverse: Boolean) =
            IrFactoryImpl.buildFun { name = Name.identifier("choose"); returnType = first.symbol.typeWith() }.apply {
                this.parent = parent
                val types = listOf(first.symbol.typeWith(), second.symbol.typeWith())
                (if (reverse) types.reversed() else types).forEachIndexed { index, type ->
                    addValueParameter("p$index", type)
                }
            }
        val base = BirEmitter().declarationId(declaration(first, false))
        assertEquals(base, BirEmitter().declarationId(declaration(first, false)))
        assertNotEquals(base, BirEmitter().declarationId(declaration(first, true)))
        assertNotEquals(base, BirEmitter().declarationId(declaration(second, false)))
    }

    @Test
    fun callableKeysUseBinderPositionsRatherThanSourceNames() {
        val container = owner("Box")
        val outer = parameter(container, "T", 0)
        container.typeParameters = listOf(outer)
        fun key(name: String, useOwner: Boolean): String {
            val fn = IrFactoryImpl.buildFun { this.name = Name.identifier("get"); returnType = outer.defaultType }
                .apply { parent = container }
            val inner = parameter(fn, name, 0)
            fn.typeParameters = listOf(inner)
            fn.addValueParameter("value", (if (useOwner) outer else inner).defaultType)
            return BirEmitter().declarationId(fn)
        }
        // Independently encoded V1 vector: identitytest.Box<!0>.get<!!0>(!!0): !0.
        assertEquals("dotkt-declaration-v1:e9025e7c9decc614261d1ec8976e63210ef2840a2e8b271af672e190166dbcbe", key("U", false))
        assertEquals(key("U", false), key("Renamed", false))
        assertNotEquals(key("T", false), key("T", true))

        val array = owner("Array", fragment(FqName("kotlin")))
        array.typeParameters = listOf(parameter(array, "E", 0))
        fun overload(isVararg: Boolean): String {
            val fn = IrFactoryImpl.buildFun { name = Name.identifier("choose"); returnType = outer.defaultType }
                .apply { parent = container }
            val item = parameter(fn, if (isVararg) "U" else "V", 0)
            fn.typeParameters = listOf(item)
            val slot = fn.addValueParameter("items", array.symbol.typeWith(item.defaultType))
            if (isVararg) slot.varargElementType = item.defaultType
            return BirEmitter().declarationId(fn)
        }
        assertNotEquals(overload(false), overload(true))
    }

    @Test
    fun selectedDeclarationsIgnoreAmbientGenericFramesAndRestoreCallerState() {
        val outer = owner("Outer")
        val t = parameter(outer, "T", 0)
        outer.typeParameters = listOf(t)
        val inner = owner("Inner", outer, inner = true)
        val u = parameter(inner, "U", 0)
        inner.typeParameters = listOf(u)
        val method = IrFactoryImpl.buildFun { name = Name.identifier("read"); returnType = t.defaultType }
            .apply { parent = inner }
        val v = parameter(method, "V", 0).apply { superTypes = listOf(t.defaultType, u.defaultType) }
        method.typeParameters = listOf(v)
        method.returnType = v.defaultType
        method.addValueParameter("outer", t.defaultType)
        method.addValueParameter("inner", u.defaultType)
        val constructor = IrFactoryImpl.buildConstructor { returnType = inner.symbol.typeWith(u.defaultType, t.defaultType) }
            .apply { parent = inner; addValueParameter("value", u.defaultType) }
        val property = IrFactoryImpl.buildProperty { name = Name.identifier("value"); isVar = true }
            .apply { parent = inner }
        val getter = property.addGetter { returnType = u.defaultType }
        val unit = owner("Unit", fragment(FqName("kotlin")))
            .symbol.typeWith()
        val setter = property.addSetter { returnType = unit }.apply { addValueParameter("value", u.defaultType) }
        val local = IrFactoryImpl.buildFun { name = Name.identifier("local"); returnType = v.defaultType }
            .apply { parent = method; addValueParameter("value", v.defaultType) }
        val localOwner = owner("Local", method)
        val localMember = IrFactoryImpl.buildFun { name = Name.identifier("read"); returnType = v.defaultType }
            .apply { parent = localOwner; addValueParameter("value", v.defaultType) }
        fun emitter() = BirEmitter().apply {
            liftedClassFrames[localOwner] = LiftedClassFrame(setOf(v), staticOwner = null, ownerCount = 0)
        }
        val replacement = owner("CallerOnly").symbol.typeWith()
        val parameters = listOf(t, u, v)
        val declarations = listOf<IrFunction>(method, constructor, getter, setter, local, localMember)
        for (declaration in declarations) {
            val expected = emitter().declarationId(declaration)
            for (mode in 0..3) {
                val emitter = emitter()
                if (mode == 0 || mode == 3)
                    parameters.forEach { emitter.typeArgSubst[it] = TypeNode.Fqn("identitytest.CallerOnly") }
                if (mode == 1 || mode == 3) {
                    emitter.liftedTypeArgSubst[outer to 0] = TypeNode.Fqn("identitytest.CallerOnly")
                    emitter.liftedTypeArgSubst[method to 0] = TypeNode.Tv("method", 7)
                }
                if (mode == 2 || mode == 3) {
                    emitter.defaultTypeFrame = DefaultTypeFrame(
                        values = { if (it.classifierOrNull in parameters.map { p -> p.symbol }) replacement else it },
                        arguments = { if (it.classifierOrNull == v.symbol) null else replacement },
                    )
                    emitter.defaultTypeArgumentDepth = 1
                }
                val substitutions = emitter.typeArgSubst.toMap()
                val lifts = emitter.liftedTypeArgSubst.toMap()
                val defaults = emitter.defaultTypeFrame
                val depth = emitter.defaultTypeArgumentDepth
                assertEquals(expected, emitter.declarationId(declaration), "${declaration.name}, mode=$mode")
                assertEquals(substitutions, emitter.typeArgSubst)
                assertEquals(lifts, emitter.liftedTypeArgSubst)
                assertSame(defaults, emitter.defaultTypeFrame)
                assertEquals(depth, emitter.defaultTypeArgumentDepth)
                emitter.typeArgSubst.clear()
                emitter.liftedTypeArgSubst.clear()
                emitter.defaultTypeFrame = DefaultTypeFrame()
                emitter.defaultTypeArgumentDepth = 0
                assertEquals(expected, emitter.declarationId(declaration), "first-visit cache")
            }
        }
    }
}
