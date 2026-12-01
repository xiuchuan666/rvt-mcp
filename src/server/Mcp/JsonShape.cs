using System;
using System.Text.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    /// <summary>
    /// Shape and type checks for tool arguments whose MCP parameter type must accept more than one
    /// JSON shape. A parameter declared as <c>int</c>, <c>double</c> or <c>int[]</c> is checked by the
    /// MCP SDK before the tool body runs, so a value of another JSON kind reaches the client only as
    /// "An error occurred invoking '&lt;tool&gt;'." and the tool cannot explain itself. These helpers take
    /// the value the SDK bound and answer with a message the shell returns as a failure envelope
    /// (<c>{"success":false,"error":...}</c>), so the agent always sees what was wrong.
    /// </summary>
    internal static class JsonShape
    {
        /// <summary>
        /// Reads an optional JSON object. Accepts a JSON object, the same object encoded as a JSON
        /// string (for clients that can only send text), and CLR objects that convert to one.
        /// </summary>
        internal static bool TryGetObject(object value, string parameterName, out JObject result, out string error)
        {
            result = null;
            if (!TryToken(value, parameterName, out var token, out error)) return false;
            if (token == null) return true;
            if (token is JObject jObject)
            {
                result = jObject;
                return true;
            }
            if (token.Type == JTokenType.String)
            {
                var text = token.Value<string>();
                try
                {
                    result = JObject.Parse(text);
                    return true;
                }
                catch (Exception ex)
                {
                    error = parameterName + " 不是合法的 JSON 对象：" + ex.Message +
                            "（" + parameterName + " must be a JSON object containing valid JSON text.）";
                    return false;
                }
            }
            error = parameterName + " 必须是 JSON 对象（字段名到值的映射，收到" + Describe(token) + "）。" +
                    parameterName + " must be a JSON object; received " + Describe(token) + ".";
            return false;
        }

        /// <summary>
        /// Reads an optional JSON array. Accepts a JSON array, the same array encoded as a JSON
        /// string when <paramref name="acceptJsonString"/> is set, and CLR sequences.
        /// </summary>
        internal static bool TryGetArray(object value, string parameterName, out JArray result, out string error,
            bool acceptJsonString = true)
        {
            result = null;
            if (!TryToken(value, parameterName, out var token, out error)) return false;
            if (token == null) return true;
            if (token is JArray jArray)
            {
                result = jArray;
                return true;
            }
            if (token.Type == JTokenType.String)
            {
                if (!acceptJsonString)
                {
                    error = parameterName + " 必须是 JSON 数组，不能写成字符串（收到字符串 \"" + token.Value<string>() +
                            "\"）。" + parameterName + " must be a JSON array, not a string; received \"" +
                            token.Value<string>() + "\".";
                    return false;
                }
                var text = token.Value<string>();
                try
                {
                    result = JArray.Parse(text);
                    return true;
                }
                catch (Exception ex)
                {
                    error = parameterName + " 不是合法的 JSON 数组：" + ex.Message +
                            "（" + parameterName + " must be a JSON array containing valid JSON text.）";
                    return false;
                }
            }
            error = parameterName + " 必须是 JSON 数组（收到" + Describe(token) + "）。" +
                    parameterName + " must be a JSON array; received " + Describe(token) + ".";
            return false;
        }

        /// <summary>Reads an optional JSON boolean. A string such as "true" is rejected, not coerced.</summary>
        internal static bool TryGetBoolean(object value, string parameterName, out bool? result, out string error)
        {
            result = null;
            if (!TryToken(value, parameterName, out var token, out error)) return false;
            if (token == null) return true;
            if (token.Type == JTokenType.Boolean)
            {
                result = token.Value<bool>();
                return true;
            }
            error = parameterName + " 必须是布尔值 true 或 false（收到" + Describe(token) + "）。" +
                    parameterName + " must be true or false; received " + Describe(token) + ".";
            return false;
        }

        /// <summary>
        /// Reads an optional whole number. Accepts a JSON integer and an integer-valued JSON number
        /// such as <c>2.0</c>; a fraction, a boolean, an array and a numeric string are rejected with a
        /// message naming what arrived, because the SDK's silent coercion hid those mistakes.
        /// </summary>
        internal static bool TryGetInteger(object value, string parameterName, out int? result, out string error)
        {
            result = null;
            if (!TryToken(value, parameterName, out var token, out error)) return false;
            if (token == null) return true;
            if (token.Type == JTokenType.Integer)
            {
                try
                {
                    result = token.Value<int>();
                    return true;
                }
                catch
                {
                    error = IntegerError(parameterName, Describe(token));
                    return false;
                }
            }
            if (token.Type == JTokenType.Float)
            {
                var number = token.Value<double>();
                if (!double.IsNaN(number) && !double.IsInfinity(number) && number == Math.Floor(number)
                    && number >= int.MinValue && number <= int.MaxValue)
                {
                    result = (int)number;
                    return true;
                }
            }
            error = IntegerError(parameterName, Describe(token));
            return false;
        }

        /// <summary>Reads an optional JSON number. Numeric strings are rejected; pass the number itself.</summary>
        internal static bool TryGetNumber(object value, string parameterName, out double? result, out string error)
        {
            result = null;
            if (!TryToken(value, parameterName, out var token, out error)) return false;
            if (token == null) return true;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                var number = token.Value<double>();
                if (!double.IsNaN(number) && !double.IsInfinity(number))
                {
                    result = number;
                    return true;
                }
            }
            error = parameterName + " 必须是数字（收到" + Describe(token) + "）。" +
                    parameterName + " must be a number; received " + Describe(token) + ".";
            return false;
        }

        private static string IntegerError(string parameterName, string received) =>
            parameterName + " 必须是整数（收到" + received + "）。" +
            parameterName + " must be an integer; received " + received + ".";

        private static string Describe(JToken token)
        {
            switch (token.Type)
            {
                case JTokenType.String:
                    return "字符串 \"" + token.Value<string>() + "\" (string)";
                case JTokenType.Boolean:
                    return token.Value<bool>() ? "true (boolean)" : "false (boolean)";
                case JTokenType.Array:
                    return "数组 (array)";
                case JTokenType.Object:
                    return "对象 (object)";
                case JTokenType.Integer:
                case JTokenType.Float:
                    return token.ToString(Formatting.None);
                default:
                    return token.ToString(Formatting.None);
            }
        }

        /// <summary>
        /// Converts the value the MCP SDK bound into a JSON token. A JSON string stays a string token:
        /// the object and array readers decide whether that string may carry their JSON text.
        /// </summary>
        private static bool TryToken(object value, string parameterName, out JToken token, out string error)
        {
            token = null;
            error = null;
            if (value == null) return true;

            if (value is JToken existing)
            {
                if (existing.Type != JTokenType.Null) token = existing;
                return true;
            }

            if (value is JsonElement element)
            {
                switch (element.ValueKind)
                {
                    case JsonValueKind.Null:
                    case JsonValueKind.Undefined:
                        return true;
                    case JsonValueKind.String:
                        var text = element.GetString();
                        if (!string.IsNullOrWhiteSpace(text)) token = new JValue(text);
                        return true;
                    default:
                        try
                        {
                            token = JToken.Parse(element.GetRawText());
                            return true;
                        }
                        catch (Exception ex)
                        {
                            error = parameterName + " 不是合法的 JSON：" + ex.Message +
                                    "（" + parameterName + " is not valid JSON.）";
                            return false;
                        }
                }
            }

            if (value is string raw)
            {
                if (!string.IsNullOrWhiteSpace(raw)) token = new JValue(raw);
                return true;
            }

            try
            {
                var converted = McpJsonInput.FromObject(value);
                if (converted.Type != JTokenType.Null) token = converted;
                return true;
            }
            catch (Exception ex)
            {
                error = parameterName + " 无法解析为 JSON：" + ex.Message +
                        "（" + parameterName + " could not be read as JSON.）";
                return false;
            }
        }
    }
}
