using System.Reflection;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Runtime reflection-based Adapter generator delegating every interface property getter, setter, and method
/// to IoC strategies registered in <see cref="ScopedRuleContainer"/> (PRAC02, LEC06: DIP + OCP + Adapter).
/// </summary>
public static class DynamicAdapterGenerator
{
    public static TInterface Create<TInterface>(ScopedRuleContainer container, object target)
        where TInterface : class
    {
        return (TInterface)Create(typeof(TInterface), container, target);
    }

    public static object Create(Type interfaceType, ScopedRuleContainer container, object target)
    {
        ArgumentNullException.ThrowIfNull(interfaceType);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(target);

        if (!interfaceType.IsInterface)
        {
            throw new ArgumentException(
                $"DynamicAdapterGenerator requires an interface type, but received '{interfaceType.FullName}'.",
                nameof(interfaceType));
        }

        object proxyInstance = DispatchProxy.Create(interfaceType, typeof(IoCAdapterProxy));
        IoCAdapterProxy adapter = (IoCAdapterProxy)proxyInstance;
        adapter.Configure(interfaceType, container, target);
        return proxyInstance;
    }

    /// <summary>
    /// Concrete <see cref="DispatchProxy"/> base class emitted at runtime for generated adapters.
    /// Convention:
    /// <list type="bullet">
    /// <item><description><c>get_Prop</c> -> resolves <c>&lt;FullInterfaceName&gt;.&lt;Prop&gt;</c> with <c>(target)</c></description></item>
    /// <item><description><c>set_Prop</c> -> resolves <c>Action</c> at <c>&lt;FullInterfaceName&gt;.&lt;Prop&gt;.Set</c> with <c>(target, value)</c></description></item>
    /// <item><description>void method -> resolves <c>Action</c> at <c>&lt;FullInterfaceName&gt;.&lt;Method&gt;</c> with <c>(target, args...)</c></description></item>
    /// <item><description>non-void method -> resolves <c>object</c> at <c>&lt;FullInterfaceName&gt;.&lt;Method&gt;</c> with <c>(target, args...)</c></description></item>
    /// </list>
    /// </summary>
    public class IoCAdapterProxy : DispatchProxy
    {
        private string _interfacePrefix = string.Empty;
        private ScopedRuleContainer _container = null!;
        private object _target = null!;

        internal void Configure(Type interfaceType, ScopedRuleContainer container, object target)
        {
            _interfacePrefix = interfaceType.FullName!;
            _container = container;
            _target = target;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            MethodInfo method = targetMethod!;
            object?[] callArgs = args!;

            if (method.IsSpecialName && method.Name.StartsWith("get_", StringComparison.Ordinal))
            {
                string propertyName = method.Name["get_".Length..];
                string key = $"{_interfacePrefix}.{propertyName}";
                return ResolveRequired<object>(key, [_target]);
            }

            if (method.IsSpecialName && method.Name.StartsWith("set_", StringComparison.Ordinal))
            {
                string propertyName = method.Name["set_".Length..];
                string key = $"{_interfacePrefix}.{propertyName}.Set";
                Action setterCommand = ResolveRequired<Action>(key, [_target, callArgs[0]]);
                setterCommand();
                return null;
            }

            object?[] combinedArgs = new object?[callArgs.Length + 1];
            combinedArgs[0] = _target;
            Array.Copy(callArgs, 0, combinedArgs, 1, callArgs.Length);

            string methodKey = $"{_interfacePrefix}.{method.Name}";
            if (method.ReturnType == typeof(void))
            {
                Action actionCommand = ResolveRequired<Action>(methodKey, combinedArgs);
                actionCommand();
                return null;
            }

            return ResolveRequired<object>(methodKey, combinedArgs);
        }

        private TResult ResolveRequired<TResult>(string key, object?[] args)
        {
            DomainResult<TResult> resolved = _container.Resolve<TResult>(key, args);
            if (resolved.IsFailure)
            {
                throw new InvalidOperationException(
                    $"Adapter strategy '{key}' could not be resolved: {resolved.Error.Code} – {resolved.Error.Message}");
            }

            return resolved.Value;
        }
    }
}
