using System;
using System.Reflection;
using System.Runtime.ExceptionServices;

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
        // Set only by Create, for handlers it can bind. When null, Invoke calls the handler through reflection.
        private Action<object, object> invoke;

        public WeakDelegate(Delegate @delegate)
        {
            // A combined delegate exposes its last target and method, so only that handler is called and compared.
            reference = new WeakReference(@delegate.Target);
            method = @delegate.Method;
        }

        private static readonly MethodInfo BindMethod = typeof(WeakDelegate)
            .GetMethod(nameof(Bind), BindingFlags.Static | BindingFlags.NonPublic);

        internal static WeakDelegate Create<T>(Action<T> subscription)
        {
            var handler = new WeakDelegate(subscription);
            if (subscription.Target == null) return handler;

            // Struct instance methods need a receiver by reference and virtual generic methods cannot bind open.
            var isStructMethod = !handler.method.IsStatic && subscription.Target is ValueType;
            var isVirtualGeneric = handler.method.IsVirtual && handler.method.IsGenericMethod;
            if (isStructMethod || isVirtualGeneric) return handler;

            // The target type is only known at runtime, so close Bind over it here.
            var bind = BindMethod.MakeGenericMethod(subscription.Target.GetType(), typeof(T));
            handler.invoke = (Action<object, object>)bind.Invoke(null, new object[] { handler.method });
            return handler;
        }

        private static Action<object, object> Bind<TTarget, T>(MethodInfo method)
        {
            // Leave the first argument open so the cached delegate never owns the subscriber.
            var call = (Action<TTarget, T>)Delegate.CreateDelegate(typeof(Action<TTarget, T>), method);
            return (target, payload) => call((TTarget)target, (T)payload);
        }

        public T Invoke<T>(object[] parameters)
        {
            var obj = reference.Target;
            object result = null;
            if (obj != null) result = method.Invoke(obj, parameters);

            return (T)result;
        }

        // DedicatedServer traces the single public non-generic Invoke for each subscriber.
        public void Invoke(object payload)
        {
            var obj = reference.Target;
            if (obj == null) return;

            if (invoke != null)
            {
                invoke(obj, payload);
                return;
            }

            try
            {
                method.Invoke(obj, new[] { payload });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                // Only reflection wraps the handler's exception. Keep its original stack for the broker log.
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            }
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
