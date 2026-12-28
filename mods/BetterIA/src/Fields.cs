// Castle Story Fix - Better IA : fast access to the game's private fields ("Performance" parts)
//
// Read and write a private field through a delegate created once (DynamicMethod: a plain ldfld/stfld), without
// reflection or allocation at each call. Accesses are tried at install time: if they fail, the part concerned is not
// hooked and the game keeps its behaviour.
using System;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace CastleStoryFix
{
    // Reference equality (without UnityEngine.Object equality, no native call).
    internal sealed class SameRef<T> : System.Collections.Generic.IEqualityComparer<T> where T : class
    {
        internal static readonly SameRef<T> Instance = new SameRef<T>();
        public bool Equals(T a, T b) { return ReferenceEquals(a, b); }
        public int GetHashCode(T o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
    }

    internal static class Fields
    {
        // Instance field of T (or a parent class), read as F. Exception if missing or of an unexpected type.
        internal static Func<T, F> Getter<T, F>(string name) where T : class
        {
            FieldInfo fi = AccessTools.Field(typeof(T), name);
            if (fi == null) throw new Exception(typeof(T).Name + "." + name + " not found");
            if (fi.IsStatic) throw new Exception(typeof(T).Name + "." + name + " is static");
            if (fi.FieldType != typeof(F)) throw new Exception(typeof(T).Name + "." + name + " is of type " + fi.FieldType.Name);
            var dm = new DynamicMethod("CSF_BIA_get_" + typeof(T).Name + "_" + name, typeof(F), new[] { typeof(T) }, typeof(Fields).Module, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            var g = (Func<T, F>)dm.CreateDelegate(typeof(Func<T, F>));
            // test: on null, an allowed access throws NullReferenceException; a refused access throws something else
            try { g(null); } catch (NullReferenceException) { }
            return g;
        }

        internal static Action<T, F> Setter<T, F>(string name) where T : class
        {
            FieldInfo fi = AccessTools.Field(typeof(T), name);
            if (fi == null) throw new Exception(typeof(T).Name + "." + name + " not found");
            if (fi.IsStatic) throw new Exception(typeof(T).Name + "." + name + " is static");
            if (fi.FieldType != typeof(F)) throw new Exception(typeof(T).Name + "." + name + " is of type " + fi.FieldType.Name);
            var dm = new DynamicMethod("CSF_BIA_set_" + typeof(T).Name + "_" + name, null, new[] { typeof(T), typeof(F) }, typeof(Fields).Module, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, fi);
            il.Emit(OpCodes.Ret);
            var a = (Action<T, F>)dm.CreateDelegate(typeof(Action<T, F>));
            try { a(null, default(F)); } catch (NullReferenceException) { }
            return a;
        }

        // Instance method (even private) as an open delegate, D = delegate whose first argument is the instance.
        internal static D Method<D>(Type type, string name, Type[] args) where D : class
        {
            MethodInfo mi = AccessTools.Method(type, name, args);
            if (mi == null) throw new Exception(type.Name + "." + name + " not found");
            D d = Delegate.CreateDelegate(typeof(D), mi, false) as D;
            if (d == null) throw new Exception(type.Name + "." + name + ": unexpected signature");
            return d;
        }

        internal static MethodInfo Need(Type type, string name, Type[] args = null)
        {
            MethodInfo mi = args == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, args);
            if (mi == null) throw new Exception(type.Name + "." + name + " not found");
            return mi;
        }
    }
}
