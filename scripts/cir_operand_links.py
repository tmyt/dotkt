"""Physical CIR link roles shared by the schema and sanity checks."""


def compatible_refs(k, node):
    def matches(key, kind=None, static=None):
        ref = node.get(key)
        if not isinstance(ref, dict):
            return True  # presence and wire shape belong to the caller
        if kind:
            return ref.get("kind") == kind
        if ref.get("kind") not in ("method", "eventAccessor", "propertyAccessor"):
            return False
        if static is None:
            return True
        conventions = ("static", "varargStatic") if static else ("instance", "varargInstance")
        return ref.get("callingConvention") in conventions

    if k in ("new", "newClr", "constructorDefinition"):
        return matches("memberRef", "ctor")
    if k in ("fieldInfo", "field", "setField", "setFieldExpr", "clrPropGet", "clrPropSet"):
        if node.get("member") == "accessor":
            return matches("memberRef", static=node.get("static", False))
        return matches("memberRef", "field")
    if k in ("staticField", "staticFieldSet", "clrStaticField", "lateinitGet"):
        return matches("fieldRef", "field")
    if k in ("newDelegate", "newBoundDelegate", "newBoundClrDelegate", "newClrStaticDelegate"):
        if not matches("delegateCtorRef", "ctor"):
            return False
    if k in ("callStatic", "newDelegate", "newClrStaticDelegate"):
        return matches("memberRef", static=True)
    if k in ("callInstance", "constrainedCall", "newBoundDelegate", "newBoundClrDelegate", "clrInstance"):
        return matches("memberRef", static=False)
    if k in ("clrEventAdd", "clrEventRemove"):
        return matches("memberRef", static=node.get("static"))
    if k == "methodDefinition":
        return matches("memberRef")
    if k in ("delegateInvoke", "newArrayInit", "clrEventAccessorImpl"):
        return (matches("invokeRef", static=False) and matches("combineRef", static=True)
                and matches("removeRef", static=True) and matches("compareExchangeRef", static=True))
    return True
