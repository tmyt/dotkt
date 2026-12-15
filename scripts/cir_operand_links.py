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

    if k in ("methodDefinition", "constructedMethodInfo", "constructorDefinition", "fieldInfo"):
        if not matches("fromHandleRef", static=True):
            return False
    if k in ("safeCastValue", "nullableWrap", "spreadConcat"):
        return matches("ctorRef", "ctor") and (k != "spreadConcat" or all(
            matches(key, static=False) for key in ("addRef", "addRangeRef", "toArrayRef")))
    if k in ("nullableHasValue", "nullableValue"):
        return matches("hasValueRef" if k == "nullableHasValue" else "valueRef", static=False)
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
    if k in ("callStatic", "clrStatic", "clrGenericStatic", "newDelegate", "newClrStaticDelegate"):
        return matches("memberRef", static=True)
    if k in ("callInstance", "constrainedCall", "newBoundDelegate", "newBoundClrDelegate", "clrInstance", "clrGenericInstance"):
        return matches("memberRef", static=False)
    if k in ("clrEventAdd", "clrEventRemove"):
        return matches("memberRef", static=node.get("static"))
    if k in ("methodDefinition", "constructedMethodInfo"):
        return matches("memberRef")
    if k in ("delegateInvoke", "newArrayInit", "clrEventAccessorImpl"):
        return (matches("invokeRef", static=False) and matches("combineRef", static=True)
                and matches("removeRef", static=True) and matches("compareExchangeRef", static=True))
    return True


# Mirror the final CIR executable linkage rule; required fields are checked by
# the schema and neither checker infers a target from the operand's name.
_DECLARATION_LINKS = dict.fromkeys(
    ("callStatic", "callInstance", "constrainedCall", "newDelegate", "newBoundDelegate", "methodDefinition"),
    ("memberRef", "localMethodDefinitionSlot"))
_DECLARATION_LINKS.update(dict.fromkeys(("new", "constructorDefinition"), ("memberRef", "localCtorIndex")))
_DECLARATION_LINKS.update(dict.fromkeys(
    ("fieldInfo", "field", "setField", "setFieldExpr"), ("memberRef", "localFieldDefinitionSlot")))
_DECLARATION_LINKS.update(dict.fromkeys(("staticField", "staticFieldSet"), ("fieldRef", "localFieldDefinitionSlot")))
_DECLARATION_LINKS.update(dict.fromkeys(
    ("clrInstance", "clrPropGet", "clrPropSet", "newBoundClrDelegate", "newClrStaticDelegate", "clrEventAdd", "clrEventRemove"),
    ("memberRef",)))
_DECLARATION_LINKS.update(dict.fromkeys(("delegateInvoke", "newArrayInit"), ("invokeRef", "localDelegateInvokeSlot")))


def has_selected_operand(k, node):
    def one_link(reference, local=None):
        if reference in node:
            return node[reference] is not None and local not in node
        return local is not None and type(node.get(local)) is int and node[local] >= 0

    if k == "newArrayInit" and "localDelegateInvokeSlot" in node and node.get("funcType") is None:
        return False
    if not compatible_refs(k, node):
        return False
    if k == "lateinitGet":
        return ("fieldRef" not in node and "localFieldDefinitionSlot" not in node if node.get("value") is not None
                else one_link("fieldRef", "localFieldDefinitionSlot"))
    if k in ("field", "setField", "setFieldExpr") and node.get("member") == "accessor":
        return node.get("memberRef") is not None and "localFieldDefinitionSlot" not in node
    if k in ("newDelegate", "newBoundDelegate", "newBoundClrDelegate", "newClrStaticDelegate"):
        if not one_link("delegateCtorRef", "localDelegateCtorIndex"):
            return False
    if k == "clrEventAccessorImpl":
        if node.get("kind") == "raise":
            return one_link("invokeRef", "localDelegateInvokeSlot")
        if node.get("kind") in ("add", "remove"):
            key = "combineRef" if node["kind"] == "add" else "removeRef"
            return node.get(key) is not None and node.get("compareExchangeRef") is not None
    links = _DECLARATION_LINKS.get(k)
    return not links or one_link(*links)
