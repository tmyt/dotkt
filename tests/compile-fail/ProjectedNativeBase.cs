namespace ProjectedNativeBase;

public class Root { }
public interface IMark { }
public class NativeRoot<A> where A : Root, IMark { }
public interface INative<A> where A : Root, IMark { }
public class RelatedRoot<T> { }
public class SplitPair<C, M> : RelatedRoot<M> where C : Root where M : IMark { }
public interface IRelated<C, M, U> where C : Root where M : IMark where U : RelatedRoot<C> { }
