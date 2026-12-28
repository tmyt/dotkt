using System.Reflection;
using System.Reflection.Metadata;

namespace DotKt.Watch;

internal static class UpdateHandlers
{
    internal static Notification Notify(Type[]? types)
    {
        var handlers = new List<Type>();
        var failures = new List<Exception>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic))
        {
            try { handlers.AddRange(assembly.GetCustomAttributes<MetadataUpdateHandlerAttribute>().Select(a => a.HandlerType)); }
            catch (Exception e) { failures.Add(new Exception($"Inspecting {assembly.FullName}: {e.Message}", e)); }
        }
        var invoked = Notification.NoHandlers;
        Deliver("ClearCache");
        Deliver("UpdateApplication");
        if (failures.Count != 0) throw new AggregateException(failures);
        return invoked;

        void Deliver(string phase)
        {
            foreach (var handler in handlers)
            {
                try
                {
                    const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                    var method = handler.GetMethod(phase, 0, flags | BindingFlags.ExactBinding, null, [typeof(Type[])], null);
                    if (method?.ReturnType != typeof(void)) continue;
                    method.CreateDelegate<Action<Type[]?>>()(types);
                    invoked = phase == "UpdateApplication" ? Notification.Delivered : Notification.CacheCleared;
                }
                catch (Exception ex) { failures.Add(new Exception($"{phase}: {ex.GetBaseException().Message}", ex)); }
            }
        }
    }
}
