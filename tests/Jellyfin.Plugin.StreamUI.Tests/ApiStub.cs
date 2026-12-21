using System.Reflection;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>
/// Implements an interface from a handful of delegates, for Jellyfin interfaces that are far too large to write
/// out by hand. A call without a delegate throws, so a test notices when code starts to depend on something new.
/// </summary>
public class ApiStub<T> : DispatchProxy
    where T : class
{
    private readonly Dictionary<string, Func<MethodInfo, object?[], object?>> _methods = new(StringComparer.Ordinal);

    /// <summary>Gets the stubbed interface.</summary>
    public T Object => (T)(object)this;

    /// <summary>Gets every call received, as method names in order.</summary>
    public List<string> Calls { get; } = [];

    public static ApiStub<T> New() => (ApiStub<T>)(object)Create<T, ApiStub<T>>();

    /// <summary>Handles every overload of <paramref name="method"/> (events are add_Name and remove_Name).</summary>
    public ApiStub<T> On(string method, Func<object?[], object?> handler)
    {
        _methods[method] = (_, args) => handler(args);
        return this;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var name = targetMethod!.Name;
        lock (Calls)
        {
            Calls.Add(name);
        }

        return _methods.TryGetValue(name, out var handler)
            ? handler(targetMethod, args ?? [])
            : throw new NotSupportedException($"{typeof(T).Name}.{name} is not stubbed");
    }
}
