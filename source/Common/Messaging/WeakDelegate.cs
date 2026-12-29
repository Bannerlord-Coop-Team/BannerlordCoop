using System;
using System.Linq.Expressions;
using System.Reflection;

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
        private Action<object, object> invoke;

        public WeakDelegate(Delegate @delegate)
        {
            reference = new WeakReference(@delegate.Target);
            method = @delegate.Method;
        }

        private static readonly MethodInfo BindMethod = typeof(WeakDelegate)
            .GetMethod(nameof(Bind), BindingFlags.Static | BindingFlags.NonPublic);

        internal static WeakDelegate Create<T>(Action<T> subscription)
        {
            var handler = new WeakDelegate(subscription);
            if (subscription.Target == null) return handler;

            // The last method and target are also what Equals uses for multicast subscriptions.
            var bind = BindMethod.MakeGenericMethod(subscription.Target.GetType(), typeof(T));
            handler.invoke = (Action<object, object>)bind.Invoke(null, new object[] { handler.method });
            return handler;
        }

        private static Action<object, object> Bind<TTarget, T>(MethodInfo method)
        {
            // Open delegates cannot bind virtual generic methods, and struct methods need the receiver by reference.
            if (!method.IsStatic && (typeof(TTarget).IsValueType || (method.IsVirtual && method.IsGenericMethod)))
            {
                var instance = Expression.Parameter(typeof(object));
                var argument = Expression.Parameter(typeof(object));
                var receiver = typeof(TTarget).IsValueType
                    ? Expression.Unbox(instance, typeof(TTarget))
                    : Expression.Convert(instance, typeof(TTarget));
                var body = Expression.Call(receiver, method, Expression.Convert(argument, typeof(T)));
                return Expression.Lambda<Action<object, object>>(body, instance, argument).Compile();
            }

            // Leave the first argument open so the cached delegate never owns the subscriber.
            var call = (Action<TTarget, T>)Delegate.CreateDelegate(typeof(Action<TTarget, T>), method);
            return (target, payload) => call((TTarget)target, (T)payload);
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
            if (invoke == null || parameters is null or object[])
                return method.Invoke(obj, (object[])parameters);

            invoke(obj, parameters);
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
