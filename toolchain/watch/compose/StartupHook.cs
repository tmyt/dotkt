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
    // The generic update agent only sees the conventional metadata handler. A
    // successful invocation does not guarantee a host was present or a frame rendered.
    internal static void UpdateApplication(Type[]? _) => ComposeUpdates.ScheduleRefresh();
}
