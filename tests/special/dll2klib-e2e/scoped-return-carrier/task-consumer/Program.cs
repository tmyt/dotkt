using System.Threading.Tasks;

Task unit = DefaultProducerKt.producerUnit();
Task<String> text = DefaultProducerKt.producerText();
await unit;
if ((await text).number != 37)
    throw new System.InvalidOperationException("C# did not observe the result of the Kotlin suspend bridge");
