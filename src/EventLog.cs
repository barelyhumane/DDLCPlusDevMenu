using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using DDLC.Screens.PoetryGameScreen;
using RenPyParser.VGPrompter.DataHolders;
using UnityEngine;

namespace DDLCPlusDevMenu
{
    // Rolling log shown in the Achievements tab: jumps, unlock events and Steam
    // achievement changes, so you can see what happened just before an achievement fired.
    internal static class EventLog
    {
        private static readonly List<string> lines = new List<string>();

        public static void Add(string kind, string text)
        {
            string stamp = "?";
            try { stamp = Time.unscaledTime.ToString("0.0", CultureInfo.InvariantCulture); } catch (Exception) { }
            lock (lines)
            {
                lines.Add("[" + stamp + "s] " + kind + ": " + text);
                if (lines.Count > 300)
                    lines.RemoveRange(0, 100);
            }
        }

        public static List<string> Recent(int count)
        {
            lock (lines)
            {
                int take = Math.Min(count, lines.Count);
                return lines.GetRange(lines.Count - take, take);
            }
        }

        public static void Clear()
        {
            lock (lines) { lines.Clear(); }
        }
    }

    // Reflection helpers for describing game objects without knowing their types.
    internal static class Inspect
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        public static bool IsSimple(object o)
        {
            if (o == null) return true;
            Type t = o.GetType();
            return t.IsPrimitive || t.IsEnum || o is string || o is decimal;
        }

        private static string Text(object v)
        {
            string s = v == null ? "null" : Convert.ToString(v, CultureInfo.InvariantCulture);
            return s != null && s.Length > 80 ? s.Substring(0, 80) + "..." : s;
        }

        private static bool IsUnity(Type t)
        {
            for (; t != null; t = t.BaseType)
                if (t == typeof(UnityEngine.Object)) return true;
            return false;
        }

        // One-line summary: type name plus up to 14 simple fields.
        public static string Summary(object o)
        {
            if (o == null) return "null";
            if (IsSimple(o)) return Text(o);
            Type t = o.GetType();
            var sb = new StringBuilder(t.Name + " {");
            int n = 0;
            for (Type c = t; c != null && c != typeof(object) && n < 14; c = c.BaseType)
            {
                FieldInfo[] fs = c.GetFields(Fields);
                for (int i = 0; i < fs.Length && n < 14; i++)
                {
                    object v;
                    try { v = fs[i].GetValue(o); }
                    catch (Exception) { continue; }
                    if (!IsSimple(v)) continue;
                    if (n > 0) sb.Append(", ");
                    sb.Append(fs[i].Name).Append('=').Append(Text(v));
                    n++;
                }
            }
            return sb.Append('}').ToString();
        }

        // Field dump of an object itself, even when it is a Unity object (Describe stops at those).
        public static void DescribeTop(object o, int depth, StringBuilder sb)
        {
            if (o == null) { sb.AppendLine("null"); return; }
            Type t = o.GetType();
            sb.AppendLine(t.FullName);
            for (Type c = t; c != null && c != typeof(object); c = c.BaseType)
            {
                if (c.Namespace != null && c.Namespace.StartsWith("UnityEngine")) break;
                FieldInfo[] fs = c.GetFields(Fields);
                for (int i = 0; i < fs.Length; i++)
                {
                    object v;
                    try { v = fs[i].GetValue(o); }
                    catch (Exception) { continue; }
                    if (IsSimple(v))
                        sb.AppendLine("  " + fs[i].Name + " = " + Text(v));
                    else
                    {
                        sb.AppendLine("  " + fs[i].Name + ":");
                        Describe(v, depth - 1, sb, "    ");
                    }
                }
            }
        }

        // Method signatures with parameter and return types (the earlier dumps only had counts).
        public static void Signatures(Type type, StringBuilder sb)
        {
            if (type == null) return;
            sb.AppendLine("== " + type.FullName);
            MethodInfo[] ms = type.GetMethods(Fields | BindingFlags.Static);
            for (int i = 0; i < ms.Length; i++)
            {
                ParameterInfo[] ps = ms[i].GetParameters();
                var args = new StringBuilder();
                for (int p = 0; p < ps.Length; p++)
                {
                    if (p > 0) args.Append(", ");
                    args.Append(ps[p].ParameterType.Name).Append(' ').Append(ps[p].Name);
                }
                sb.AppendLine("  " + (ms[i].IsStatic ? "static " : "") + ms[i].ReturnType.Name + " " + ms[i].Name + "(" + args + ")");
            }
        }

        // Multi-line, depth-limited structure dump (collections capped at 25 items).
        public static void Describe(object o, int depth, StringBuilder sb, string indent)
        {
            if (o == null) { sb.AppendLine(indent + "null"); return; }
            Type t = o.GetType();
            if (IsSimple(o)) { sb.AppendLine(indent + Text(o)); return; }
            if (IsUnity(t)) { sb.AppendLine(indent + t.Name + " \"" + Text(o) + "\""); return; }
            if (depth <= 0) { sb.AppendLine(indent + Summary(o)); return; }

            IDictionary dict = o as IDictionary;
            if (dict != null)
            {
                sb.AppendLine(indent + t.Name + " (" + dict.Count + " entries)");
                int shown = 0;
                foreach (DictionaryEntry e in dict)
                {
                    if (shown++ >= 25) { sb.AppendLine(indent + "  ..."); break; }
                    sb.AppendLine(indent + "  [" + Text(e.Key) + "]");
                    Describe(e.Value, depth - 1, sb, indent + "    ");
                }
                return;
            }

            IEnumerable list = o as IEnumerable;
            if (list != null)
            {
                sb.AppendLine(indent + t.Name);
                int shown = 0;
                foreach (object item in list)
                {
                    if (shown++ >= 25) { sb.AppendLine(indent + "  ..."); break; }
                    Describe(item, depth - 1, sb, indent + "  ");
                }
                return;
            }

            sb.AppendLine(indent + t.FullName);
            for (Type c = t; c != null && c != typeof(object); c = c.BaseType)
            {
                FieldInfo[] fs = c.GetFields(Fields);
                for (int i = 0; i < fs.Length; i++)
                {
                    object v;
                    try { v = fs[i].GetValue(o); }
                    catch (Exception) { continue; }
                    if (IsSimple(v))
                        sb.AppendLine(indent + "  " + fs[i].Name + " = " + Text(v));
                    else
                    {
                        sb.AppendLine(indent + "  " + fs[i].Name + ":");
                        Describe(v, depth - 1, sb, indent + "    ");
                    }
                }
            }
        }
    }

    // Subscribes directly to UnlockSystem's public events and tracks the hooked instance
    // so handlers never leak or fail under AOT/Mono Expression compilation.
    internal sealed class UnlockEventHooks
    {
        private UnlockSystem hookedSystem;
        private float nextTry;

        public void Tick()
        {
            if (Time.unscaledTime < nextTry) return;
            nextTry = Time.unscaledTime + 3f;
            UnlockSystem system = UnlockSystem.Instance;
            if (system == null || ReferenceEquals(system, hookedSystem)) return;

            Unhook();
            try
            {
                system.OnUnlockCompletedEvent += OnCompleted;
                system.OnUnlockRecompletedEvent += OnRecompleted;
                system.OnUnlockProgressedEvent += OnProgressed;
                hookedSystem = system;
                EventLog.Add("hook", "listening to UnlockSystem events");
            }
            catch (Exception ex)
            {
                EventLog.Add("hook", "could not hook UnlockSystem: " + ex.GetBaseException().Message);
            }
        }

        public void Unhook()
        {
            if (hookedSystem == null) return;
            try
            {
                hookedSystem.OnUnlockCompletedEvent -= OnCompleted;
                hookedSystem.OnUnlockRecompletedEvent -= OnRecompleted;
                hookedSystem.OnUnlockProgressedEvent -= OnProgressed;
            }
            catch (Exception) { }
            hookedSystem = null;
        }

        private static string FormatUnlock(UnlockInfo unlock)
        {
            if (unlock == null) return "null";
            string title = string.IsNullOrEmpty(unlock.DisplayName) ? unlock.Name : unlock.DisplayName + " [" + unlock.Name + "]";
            return title;
        }

        private void OnCompleted(UnlockInfo unlock)
        {
            EventLog.Add("unlock completed", FormatUnlock(unlock));
        }

        private void OnRecompleted(UnlockInfo unlock)
        {
            EventLog.Add("unlock re-completed", FormatUnlock(unlock));
        }

        private void OnProgressed(UnlockInfo unlock, float value)
        {
            EventLog.Add("unlock progress", FormatUnlock(unlock) + " -> " + value.ToString("0.0", CultureInfo.InvariantCulture) + "%");
        }
    }
}
