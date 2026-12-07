extern alias Left;
extern alias Right;

using System.Collections.Generic;

if (ScopeCollisionKt.Choose(new Left::ScopedPhysical.Payload()) != 1 ||
    ScopeCollisionKt.Choose(new Right::ScopedPhysical.Payload()) != 2)
    throw new System.InvalidOperationException("Distinct scoped MethodDefs did not keep their own bodies.");

if (ScopeCollisionKt.ForwardLeft(new Left::ScopedPhysical.Payload()) != 1 ||
    ScopeCollisionKt.ForwardRight(new Right::ScopedPhysical.Payload()) != 2)
    throw new System.InvalidOperationException("A local call lost its selected declaration identity.");

if (ScopeCollisionKt.ChooseList(new List<Left::ScopedPhysical.Payload>()) != 3 ||
    ScopeCollisionKt.ChooseList(new List<Right::ScopedPhysical.Payload>()) != 4)
    throw new System.InvalidOperationException("A constructed signature lost its argument's defining assembly.");
