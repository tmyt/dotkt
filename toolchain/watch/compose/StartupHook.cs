using System.Reflection.Metadata;
using DotKt.Watch.Compose;

[assembly: MetadataUpdateHandler(typeof(ComposeUpdateHandler))]

// .NET's startup hook is added only to the opted-in development launch.
internal static class StartupHook
{
    public static void Initialize() => ComposeUpdates.Enable();
}

internal static class ComposeUpdateHandler
{
    // The generic update agent only sees the conventional metadata handler. A
    // successful invocation means work was scheduled, not that a frame rendered.
    internal static void UpdateApplication(Type[]? _) => ComposeUpdates.ScheduleRefresh();
}
