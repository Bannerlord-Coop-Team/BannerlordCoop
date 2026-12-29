using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Common.Messaging
{
    /// <summary>
    /// Delegate that does not hold a strong reference to the target
    /// </summary>
    public class WeakDelegate
    {
        public bool IsAlive => reference.IsAlive;
        public object Instance => reference.Target;

        public MethodInfo Method => method;

        private WeakReference reference;
        private MethodInfo method;
        private ConditionalWeakTable<object, Action<object>> invokers;

        public WeakDelegate(Delegate @delegate)
        {
            reference = new WeakReference(@delegate.Target);
            method = @delegate.Method;
        }

        internal static WeakDelegate Create<T>(Action<T> subscription)
        {
            var handler = new WeakDelegate(subscription);
            if (subscription.Target == null) return handler;

            // Method and Target describe only the last entry of a multicast delegate.
            var entries = subscription.GetInvocationList();
            var action = (Action<T>)entries[entries.Length - 1];

            // The bound action stays callable while its target lives, but cannot keep the target alive.
            handler.invokers = new ConditionalWeakTable<object, Action<object>>();
            handler.invokers.Add(action.Target, payload => action((T)payload));
            return handler;
        }

        public T Invoke<T>(object[] parameters)
        {
            return (T)Invoke(parameters);
        }

        // DedicatedServer traces the single public non-generic Invoke for each subscriber.
        public object Invoke(object parameters)
        {
            var obj = reference.Target;

            if (obj == null) return null;

            // Time policies and test brokers still pass an argument array.
            if (invokers == null || parameters is null or object[])
                return method.Invoke(obj, (object[])parameters);

            if (invokers.TryGetValue(obj, out var invoke))
                invoke(parameters);
            return null;
        }

        public override bool Equals(object obj)
        {
            if (obj is WeakDelegate weakDelegate == false) return false;

            if (weakDelegate.method != method) return false;
            if (weakDelegate.reference.Target != reference.Target) return false;

            return true;
        }

        public override int GetHashCode()
        {
            return base.GetHashCode();
        }

        private Delegate ToDelegate()
        {
            return Delegate.CreateDelegate(reference.Target.GetType(), method);
        }

        public static implicit operator WeakDelegate(Delegate d) => new WeakDelegate(d);
        public static implicit operator Delegate(WeakDelegate d) => d.ToDelegate();
    }
}
