"""Property/accessor keys excluded by both serialized IR validators."""

# Kotlin identity facts that bir2cir must consume before emitting CIR.
BIR_ONLY_ACCESSOR_FACT_KEYS = (
    "propertyName",
    "propertyAccessor",
    "propertyAssociation",
    "kotlinAccessors",
    "kotlinPropertyAccessorCarrier",
    "physicalSlotBridge",
    "inheritedImplementation",
    "inheritedDefaultAccessors",
    "inheritedDefaultMethods",
    "inheritedClassMethods",
)

# Physical Property descriptors that do not belong in BIR.
BIR_FORBIDDEN_PROPERTY_DESCRIPTOR_KEYS = ("indexParameters", "getSlot", "setSlot")
