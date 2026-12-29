using System;
using System.Reflection.Metadata;
using DotKt.Watch.Compose;
using androidx.compose.runtime;

[assembly: MetadataUpdateHandler(typeof(ComposeUpdateHandler))]

// .NET's startup hook is added only to the opted-in development launch.
internal static class StartupHook
{
    public static void Initialize()
    {
        ComposeUpdates.Enable();
        // Only framework and host runtime types cross this seam. The host
        // needs no reference to, or deployed copy of, the adapter assembly.
        AppContext.SetData("DotKt.Watch.Compose.Attach",
            (Func<Recomposer, Action<Action>, IDisposable>)ComposeUpdates.Attach);
    }
}

internal static class ComposeUpdateHandler
{
    // The watch agent or the debugger invokes this standard handler, never
    // both. Dispatch is asynchronous; notification does not confirm a frame.
    internal static void UpdateApplication(Type[]? _) => ComposeUpdates.ScheduleRefresh();
}
