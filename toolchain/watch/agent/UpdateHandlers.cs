using System.Reflection;
using System.Reflection.Metadata;

namespace DotKt.Watch;

internal static class UpdateHandlers
{
    internal static bool Notify(Type[]? types)
    {
        var handlers = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic)
            .SelectMany(a => a.GetCustomAttributes<MetadataUpdateHandlerAttribute>())
            .Select(a => a.HandlerType).ToArray();
        var failures = new List<Exception>();
        bool invoked = false;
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
                    invoked = true;
                }
                catch (Exception ex) { failures.Add(ex); }
            }
        }
    }
}
