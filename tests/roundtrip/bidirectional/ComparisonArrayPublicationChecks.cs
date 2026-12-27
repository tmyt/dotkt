using System;

static class ComparisonArrayPublicationChecks
{
    sealed class InheritsKotlin : KotlinArrayComparison { }

    internal static void Run()
    {
        foreach (var receiver in new ComparisonArrayObserver[]
        {
            new ExactComparisonArrayObserver(),
            new RawComparisonArrayObserver(),
            new ReflectiveComparisonArrayObserver(),
            new InheritedNativeArrayComparison(),
        })
            if (!ComparisonArrayPublicationKt.checkNativeArrayComparison(receiver))
                throw new InvalidOperationException($"Comparison lost the repaired array or selected slot: {receiver.GetType()}");

        if (ComparisonArrayPublicationKt.compareKotlinOnlyArray(new InheritsKotlin()) != 42)
            throw new InvalidOperationException("The C# subclass did not retain its inherited Kotlin comparison");
    }
}
