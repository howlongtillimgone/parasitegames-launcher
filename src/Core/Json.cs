// Small JSON helpers. The bot's API and Roblox's APIs answer in JSON, and the launcher reads it as plain dictionaries
// instead of typed classes, so a missing or renamed field gives a fallback value instead of a crash.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>JSON as dictionaries (the framework's own JavaScriptSerializer: nothing to ship), with forgiving getters.</summary>
    public static class Json
    {
        // A new serializer each time (it is cheap, and not guaranteed thread-safe). The limits stop a huge or deeply nested reply.
        static JavaScriptSerializer Ser() => new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024, RecursionLimit = 64 };

        /// <summary>Parses a JSON object. Null for empty text, bad JSON, or JSON that isn't an object (never throws).</summary>
        public static Dictionary<string, object> Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return Ser().DeserializeObject(text) as Dictionary<string, object>; }
            catch (Exception) { return null; }
        }

        /// <summary>Parses any JSON (object, array, string...). Objects come back as dictionaries, arrays as object[]. Null on failure.</summary>
        public static object ParseAny(string text)
        {
            try { return Ser().DeserializeObject(text); } catch (Exception) { return null; }
        }

        /// <summary>Turns dictionaries, lists and simple values into JSON text.</summary>
        public static string Write(object value) => Ser().Serialize(value);

        // The getters below are extension methods on a parsed object. They all accept a null dictionary and a missing or
        // wrongly-typed key, and then return the fallback.

        /// <summary>The raw value for a key, or null (also when the dictionary itself is null).</summary>
        public static object Get(this Dictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out var v) ? v : null;

        /// <summary>A value as text (numbers are formatted with the invariant culture).</summary>
        public static string Str(this Dictionary<string, object> d, string key, string fallback = null)
        {
            var v = d.Get(key);
            if (v == null) return fallback;
            return v is string s ? s : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        /// <summary>A whole number. Accepts numbers and numeric strings (some APIs send ids as strings).</summary>
        public static long Long(this Dictionary<string, object> d, string key, long fallback = 0)
        {
            var v = d.Get(key);
            try
            {
                if (v == null) return fallback;
                if (v is string s) return long.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var l) ? l : fallback;
                return Convert.ToInt64(v, CultureInfo.InvariantCulture);
            }
            catch (Exception) { return fallback; }
        }

        /// <summary>A decimal number, or the fallback.</summary>
        public static double Num(this Dictionary<string, object> d, string key, double fallback = 0)
        {
            var v = d.Get(key);
            try { return v == null ? fallback : Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch (Exception) { return fallback; }
        }

        /// <summary>A true/false value. Only a real JSON boolean counts; "true" as text gives the fallback.</summary>
        public static bool Bool(this Dictionary<string, object> d, string key, bool fallback = false)
        {
            var v = d.Get(key);
            return v is bool b ? b : fallback;
        }

        /// <summary>A nested object, or null.</summary>
        public static Dictionary<string, object> Obj(this Dictionary<string, object> d, string key) =>
            d.Get(key) as Dictionary<string, object>;

        /// <summary>An array of objects. Never null: an empty list when the key is missing, and items that aren't objects are skipped.</summary>
        public static List<Dictionary<string, object>> Arr(this Dictionary<string, object> d, string key)
        {
            var list = new List<Dictionary<string, object>>();
            if (d.Get(key) is IEnumerable e && !(d.Get(key) is string))
                foreach (var x in e)
                    if (x is Dictionary<string, object> o) list.Add(o);
            return list;
        }
    }
}
