using System;
using System.Collections.Generic;
using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(HandlerA))]
[assembly: MetadataUpdateHandler(typeof(HandlerB))]

static class Subject
{
    internal static int Value() => 100001;
}

static class ProbeApp
{
    static readonly List<string> Events = new();

    static void Main()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") != null ||
            Environment.GetEnvironmentVariable("DOTNET_MODIFIABLE_ASSEMBLIES") != null)
            throw new Exception("Watch settings leaked into the application environment.");
        while (Console.ReadLine() == "state")
            lock (Events)
                Console.WriteLine($"{Environment.ProcessId}|{Subject.Value()}|{string.Join(",", Events)}");
    }

    internal static void Record(string phase, Type[]? types)
    {
        var value = Subject.Value();
        bool exact = types is [var changed] && changed == typeof(Subject);
        lock (Events) Events.Add($"{phase}:{value}:{(exact ? "exact" : "wrong")}");
        if (value == 100003 && phase == "clear-a")
            throw new InvalidOperationException("Probe ClearCache failed.");
    }
}

static class HandlerA
{
    internal static void ClearCache(Type[]? types) => ProbeApp.Record("clear-a", types);
    internal static void UpdateApplication(Type[]? types) => ProbeApp.Record("update-a", types);
}

static class HandlerB
{
    internal static void ClearCache(Type[]? types) => ProbeApp.Record("clear-b", types);
    internal static void UpdateApplication(Type[]? types) => ProbeApp.Record("update-b", types);
}
