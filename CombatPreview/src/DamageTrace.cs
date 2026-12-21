using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CombatPreview
{
    internal sealed class FrozenDiagnosticJson
    {
        internal readonly string Value;
        FrozenDiagnosticJson(string value) { Value = value; }
        internal static FrozenDiagnosticJson Capture(object value) => new FrozenDiagnosticJson(DamageTrace.Json(value));
    }
    // Data-only diagnostic helpers. A sampled damage roll is never an expected value.
    public static class DamageTrace
    {
        public static int ReconstructFinal(int beforeReduction, int reduction, int? maximum)
        { return Math.Max(0, Math.Min(maximum ?? int.MaxValue, checked(beforeReduction - reduction))); }

        public static int ReplayStaticDefense(int observedBeforeReduction, DamageKind kind, DefenseProfile profile)
        {
            if (profile == null || !profile.Complete || profile.HasConsumablePool || kind == DamageKind.Unknown)
                throw new NotSupportedException("No complete static defense model");
            int reduction; profile.Reduction.TryGetValue(kind, out reduction);
            if (observedBeforeReduction < 0 || reduction < 0) throw new ArgumentOutOfRangeException();
            return profile.Immunities.Contains(kind) ? 0 : Math.Max(0, observedBeforeReduction - reduction);
        }

        // Only known DTO values; never reflect on or serialize a live game object.
        public static string Json(object value)
        {
            if (value is FrozenDiagnosticJson frozen) return frozen.Value;
            var buffer = new StringBuilder(256);
            Append(buffer, value);
            return buffer.ToString();
        }

        static void Append(StringBuilder buffer, object value)
        {
            if (value == null) buffer.Append("null");
            else if (value is FrozenDiagnosticJson frozen) buffer.Append(frozen.Value);
            else if (value is string text) DiagnosticRecorder.AppendQuoted(buffer, text);
            else if (value is bool flag) buffer.Append(flag ? "true" : "false");
            else if (value is Enum) DiagnosticRecorder.AppendQuoted(buffer, value.ToString());
            else if (value is IDictionary<string, object> dictionary)
            {
                buffer.Append('{');
                bool first = true;
                foreach (var pair in dictionary)
                {
                    if (!first) buffer.Append(',');
                    first = false;
                    DiagnosticRecorder.AppendQuoted(buffer, pair.Key);
                    buffer.Append(':');
                    Append(buffer, pair.Value);
                }
                buffer.Append('}');
            }
            else if (value is IEnumerable sequence)
            {
                buffer.Append('[');
                bool first = true;
                foreach (var item in sequence)
                {
                    if (!first) buffer.Append(',');
                    first = false;
                    Append(buffer, item);
                }
                buffer.Append(']');
            }
            else if (value is int || value is long) buffer.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            else if (value is float || value is double)
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                buffer.Append(double.IsNaN(number) || double.IsInfinity(number) ? "null" : number.ToString("R", CultureInfo.InvariantCulture));
            }
            else throw new ArgumentException("Unsupported trace value type");
        }
    }
}
