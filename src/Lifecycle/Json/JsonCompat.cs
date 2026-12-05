using System;
using System.Collections.Generic;
#if !NET
using System.Web.Script.Serialization;
#else
using System.Text.Json;
#endif

/// <summary>
/// Minimal JSON shim shared between net48 (JavaScriptSerializer) and net10.0-windows (System.Text.Json).
/// Preserves exact JavaScriptSerializer behavior on net48 with zero NuGet dependencies.
/// </summary>
public static class JsonCompat
{
    public const int DefaultMaxJsonLength = 2097152; // JavaScriptSerializer default (2 MiB)

    public static object DeserializeObject(string json, int maxJsonLength = DefaultMaxJsonLength)
    {
#if !NET
        var serializer = new JavaScriptSerializer { MaxJsonLength = maxJsonLength };
        return serializer.DeserializeObject(json);
#else
        if (json == null) throw new ArgumentNullException(nameof(json));
        if (json.Length > maxJsonLength)
        {
            throw new InvalidOperationException("JSON length exceeds maximum allowed length.");
        }
        try
        {
            using (var doc = JsonDocument.Parse(json))
            {
                return ConvertElement(doc.RootElement);
            }
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Invalid JSON input.", nameof(json), ex);
        }
#endif
    }

    public static Dictionary<string, object> DeserializeDictionary(string json, int maxJsonLength = DefaultMaxJsonLength)
    {
        return DeserializeObject(json, maxJsonLength) as Dictionary<string, object>;
    }

    public static object[] DeserializeArray(string json, int maxJsonLength = DefaultMaxJsonLength)
    {
        return DeserializeObject(json, maxJsonLength) as object[];
    }

    public static string Serialize(object value, int maxJsonLength = DefaultMaxJsonLength)
    {
#if !NET
        var serializer = new JavaScriptSerializer { MaxJsonLength = maxJsonLength };
        return serializer.Serialize(value);
#else
        string json = JsonSerializer.Serialize(value);
        if (json.Length > maxJsonLength)
        {
            throw new InvalidOperationException("Serialized JSON length exceeds maximum allowed length.");
        }
        return json;
#endif
    }

#if NET
    private static object ConvertElement(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    dict[prop.Name] = ConvertElement(prop.Value);
                }
                return dict;
            case JsonValueKind.Array:
                var list = new List<object>();
                foreach (var item in element.EnumerateArray())
                {
                    list.Add(ConvertElement(item));
                }
                return list.ToArray();
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.Number:
                if (element.TryGetInt32(out int i)) return i;
                if (element.TryGetInt64(out long l)) return l;
                if (element.TryGetDecimal(out decimal dec)) return dec;
                return element.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
            default:
                return null;
        }
    }
#endif
}
