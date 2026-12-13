using System.Threading.Tasks;
using scoped.returncarrier;

Task unit = DefaultProducerKt.producerUnit();
Task<String> text = DefaultProducerKt.producerText();
await unit;
if ((await text).number != 37)
    throw new System.InvalidOperationException("C# did not observe the result of the Kotlin suspend bridge");

CompletionInterface<CompletionRoot> throughInterface = new InterfaceCompletion<CompletionRoot>();
CompletionClass<CompletionRoot> throughClass = new ClassCompletion();
var leaf = new CompletionLeaf();
var pause = ConsumerKt.completionPause();
Task<object> fromInterface = throughInterface.completeProjected<CompletionLeaf, CompletionLeaf,
    CompletionLeaf, CompletionLeaf, CompletionRoot, CompletionRoot>(leaf, pause);
Task<object> fromClass = throughClass.completeProjected<CompletionLeaf, CompletionLeaf,
    CompletionLeaf, CompletionLeaf, CompletionRoot, CompletionRoot>(leaf, pause);
if (!Equals(await fromInterface, "interface") || !Equals(await fromClass, "class"))
    throw new System.InvalidOperationException("The selected CLR class/interface completion did not dispatch to the Kotlin override");
