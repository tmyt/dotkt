@file:OptIn(org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)

package kotc.pipeline

import org.jetbrains.kotlin.diagnostics.DiagnosticReporter
import org.jetbrains.kotlin.diagnostics.reportOn
import org.jetbrains.kotlin.descriptors.annotations.AnnotationUseSiteTarget
import org.jetbrains.kotlin.fir.FirSession
import org.jetbrains.kotlin.fir.analysis.checkers.MppCheckerKind
import org.jetbrains.kotlin.fir.analysis.checkers.checkRepeatedAnnotation
import org.jetbrains.kotlin.fir.analysis.checkers.context.CheckerContext
import org.jetbrains.kotlin.fir.analysis.checkers.declaration.DeclarationCheckers
import org.jetbrains.kotlin.fir.analysis.checkers.declaration.FirDeclarationChecker
import org.jetbrains.kotlin.fir.analysis.checkers.expression.ExpressionCheckers
import org.jetbrains.kotlin.fir.analysis.checkers.expression.FirExpressionChecker
import org.jetbrains.kotlin.fir.analysis.checkers.getDefaultUseSiteTarget
import org.jetbrains.kotlin.fir.analysis.checkers.isLhsOfAssignment
import org.jetbrains.kotlin.fir.analysis.diagnostics.FirErrors
import org.jetbrains.kotlin.fir.analysis.extensions.FirAdditionalCheckersExtension
import org.jetbrains.kotlin.fir.declarations.FirClass
import org.jetbrains.kotlin.fir.declarations.FirDeclaration
import org.jetbrains.kotlin.fir.declarations.FirProperty
import org.jetbrains.kotlin.fir.declarations.findArgumentByName
import org.jetbrains.kotlin.fir.declarations.fullyExpandedClass
import org.jetbrains.kotlin.fir.declarations.getAnnotationByClassId
import org.jetbrains.kotlin.fir.declarations.getBooleanArgument
import org.jetbrains.kotlin.fir.declarations.getStringArgument
import org.jetbrains.kotlin.fir.declarations.hasAnnotation
import org.jetbrains.kotlin.fir.declarations.toAnnotationClassLikeSymbol
import org.jetbrains.kotlin.fir.expressions.FirAnnotationCall
import org.jetbrains.kotlin.fir.expressions.FirLiteralExpression
import org.jetbrains.kotlin.fir.expressions.FirNamedArgumentExpression
import org.jetbrains.kotlin.fir.expressions.FirQualifiedAccessExpression
import org.jetbrains.kotlin.fir.expressions.impl.FirResolvedArgumentList
import org.jetbrains.kotlin.fir.extensions.FirExtensionRegistrar
import org.jetbrains.kotlin.fir.references.FirResolvedNamedReference
import org.jetbrains.kotlin.fir.resolve.toSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirConstructorSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirPropertySymbol
import org.jetbrains.kotlin.fir.types.ConeClassLikeType
import org.jetbrains.kotlin.fir.types.coneTypeOrNull
import org.jetbrains.kotlin.name.ClassId
import org.jetbrains.kotlin.name.FqName
import org.jetbrains.kotlin.name.Name

internal class ClrInteropCheckers(session: FirSession) : FirAdditionalCheckersExtension(session) {
    object Registrar : FirExtensionRegistrar() {
        override fun ExtensionRegistrarContext.configurePlugin() {
            +FirAdditionalCheckersExtension.Factory(::ClrInteropCheckers)
        }
    }

    override val expressionCheckers = object : ExpressionCheckers() {
        override val annotationCallCheckers = setOf(NamedMemberChecker, AnnotationOverloadChecker)
        override val qualifiedAccessExpressionCheckers = setOf(AnnotationOnlyConstructorChecker, WriteOnlyPropertyChecker)
    }

    override val declarationCheckers = object : DeclarationCheckers() {
        override val basicDeclarationCheckers = setOf(RepeatedAttributeViewChecker)
        override val classCheckers = setOf(ClosedBaseChecker)
    }

    // An expect supertype can be an actual typealias to a closed CLR type.
    private object ClosedBaseChecker : FirDeclarationChecker<FirClass>(MppCheckerKind.Platform) {
        private val restrictsDirectDerivation = Name.identifier("restrictsDirectDerivation")

        context(context: CheckerContext, reporter: DiagnosticReporter)
        override fun check(declaration: FirClass) {
            if (declaration.status.isExpect) return
            for (supertype in declaration.superTypeRefs) {
                val type = supertype.coneTypeOrNull as? ConeClassLikeType ?: continue
                val base = type.lookupTag.toSymbol(context.session)?.fullyExpandedClass(context.session) ?: continue
                val binding = base.fir.getAnnotationByClassId(external, context.session)
                if (binding?.getBooleanArgument(restrictsDirectDerivation) == true) {
                    reporter.reportOn(supertype.source, FirErrors.UNSUPPORTED,
                        "Cannot directly inherit from closed CLR class '${base.name}' outside its defining assembly")
                }
            }
        }
    }

    private object WriteOnlyPropertyChecker : FirExpressionChecker<FirQualifiedAccessExpression>(MppCheckerKind.Common) {
        context(context: CheckerContext, reporter: DiagnosticReporter)
        override fun check(expression: FirQualifiedAccessExpression) {
            val property = (expression.calleeReference as? FirResolvedNamedReference)?.resolvedSymbol as? FirPropertySymbol
                ?: return
            // A property reference promises a getter too. Only the assignment target needs just the setter.
            if (property.getterSymbol == null && property.setterSymbol != null && !expression.isLhsOfAssignment()) {
                reporter.reportOn(expression.source, FirErrors.UNSUPPORTED,
                    "Cannot read write-only CLR property '${property.name}'")
            }
        }
    }

    private object AnnotationOnlyConstructorChecker : FirExpressionChecker<FirQualifiedAccessExpression>(MppCheckerKind.Common) {
        private val annotationOnly = Name.identifier("annotationOnly")

        context(context: CheckerContext, reporter: DiagnosticReporter)
        override fun check(expression: FirQualifiedAccessExpression) {
            // Annotation calls are a distinct FIR node. This checks both ordinary calls and callable references.
            val constructor = (expression.calleeReference as? FirResolvedNamedReference)?.resolvedSymbol as? FirConstructorSymbol
                ?: return
            val flag = constructor.fir.getAnnotationByClassId(external, context.session)?.findArgumentByName(annotationOnly)
            if ((flag as? FirLiteralExpression)?.value == true) {
                reporter.reportOn(expression.source, FirErrors.UNSUPPORTED,
                    "This CLR attribute argument form is only available in an annotation application")
            }
        }
    }

    private object NamedMemberChecker : FirExpressionChecker<FirAnnotationCall>(MppCheckerKind.Common) {
        private val marker = ClassId.topLevel(FqName("kotlin.clr.ClrAttributeNamedArgument"))

        context(context: CheckerContext, reporter: DiagnosticReporter)
        override fun check(expression: FirAnnotationCall) {
            val args = expression.argumentList as? FirResolvedArgumentList ?: return
            // Resolution can replace source expressions (for example an array literal).
            // The member role belongs to the resolved parameter, the explicit name to the source.
            val suppliedNames = args.originalArgumentList?.arguments.orEmpty()
                .filterIsInstance<FirNamedArgumentExpression>().map { it.name }.toSet()
            for ((argument, parameter) in args.mapping) {
                if (parameter.name !in suppliedNames && parameter.hasAnnotation(marker, context.session)) {
                    reporter.reportOn(argument.source, FirErrors.UNSUPPORTED,
                        "CLR attribute member '${parameter.name}' requires a named argument ('${parameter.name} = ...')")
                }
            }
        }
    }

    private object AnnotationOverloadChecker : FirExpressionChecker<FirAnnotationCall>(MppCheckerKind.Common) {
        context(context: CheckerContext, reporter: DiagnosticReporter)
        override fun check(expression: FirAnnotationCall) {
            val constructor = (expression.calleeReference as? FirResolvedNamedReference)?.resolvedSymbol as? FirConstructorSymbol
                ?: return
            val plan = constructor.fir.clrAnnotationPlan() ?: return
            val arguments = expression.argumentList as? FirResolvedArgumentList ?: return
            val supplied = arguments.mapping.values.mapTo(hashSetOf()) { it.symbol }
            val positions = constructor.fir.valueParameters.take(plan.arity).mapIndexedNotNull { index, parameter ->
                index.takeIf { parameter.symbol in supplied }
            }.toSet()
            if (plan.select(positions) == null)
                reporter.reportOn(expression.source, FirErrors.UNSUPPORTED, unsupportedClrAnnotationArguments)
        }
    }

    private object RepeatedAttributeViewChecker : FirDeclarationChecker<FirDeclaration>(MppCheckerKind.Common) {
        private data class AttributeSite(val assembly: String, val type: String, val site: AnnotationUseSiteTarget?)
        private val physicalOwner = Name.identifier("physicalOwner")
        private val declaringAssembly = Name.identifier("declaringAssembly")

        context(context: CheckerContext, reporter: DiagnosticReporter)
        override fun check(declaration: FirDeclaration) {
            if (declaration.annotations.isEmpty() || declaration !is FirProperty && declaration.annotations.size < 2) return
            // The optional site is fixed only for a different FIR container.
            val annotations = buildList {
                for (annotation in declaration.annotations) add(annotation to null)
                if (declaration is FirProperty) {
                    // K2 can store the same use-site's annotations on the
                    // property and on the corresponding local declaration.
                    fun addSite(member: FirDeclaration?, site: AnnotationUseSiteTarget) {
                        for (annotation in member?.annotations.orEmpty()) add(annotation to site)
                    }
                    addSite(declaration.backingField, AnnotationUseSiteTarget.FIELD)
                    addSite(declaration.getter, AnnotationUseSiteTarget.PROPERTY_GETTER)
                    addSite(declaration.setter, AnnotationUseSiteTarget.PROPERTY_SETTER)
                    addSite(declaration.setter?.valueParameters?.singleOrNull(), AnnotationUseSiteTarget.SETTER_PARAMETER)
                }
            }
            if (annotations.size < 2) return
            val seen = mutableMapOf<AttributeSite, MutableSet<ClassId>>()
            for ((annotation, fixedSite) in annotations) {
                if (annotation !is FirAnnotationCall || annotation.calleeReference !is FirResolvedNamedReference) continue
                val klass = annotation.toAnnotationClassLikeSymbol(context.session) ?: continue
                val binding = klass.fir.getAnnotationByClassId(external, context.session) ?: continue
                val assembly = binding.getStringArgument(declaringAssembly) ?: continue
                val owner = binding.getStringArgument(physicalOwner) ?: continue
                val site = fixedSite ?: annotation.useSiteTarget ?: declaration.getDefaultUseSiteTarget(annotation)
                val views = seen.getOrPut(AttributeSite(assembly, owner, site)) { hashSetOf() }
                // Repeated uses of one Kotlin view are diagnosed by K2.
                if (views.add(klass.classId) && views.size > 1)
                    checkRepeatedAnnotation(annotation, annotation.source)
            }
        }
    }

    private companion object {
        val external = ClassId.topLevel(FqName("kotlin.clr.ClrExternal"))
    }
}
