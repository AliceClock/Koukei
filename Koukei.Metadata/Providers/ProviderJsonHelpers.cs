using System.Globalization;
using System.Text.Json;

namespace Koukei.Metadata.Providers;

internal static class ProviderJsonHelpers
{
    public static string? String(this JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) &&
               property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    public static int? Integer(this JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetInt32(out var value) => value,
            JsonValueKind.String when int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) => value,
            _ => null
        };
    }

    public static double? Double(this JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) &&
               property.ValueKind == JsonValueKind.Number &&
               property.TryGetDouble(out var value)
            ? value
            : null;
    }

    public static DateOnly? Date(this JsonElement element, string propertyName)
    {
        var value = element.String(propertyName);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        if (value.Length >= 4 && int.TryParse(value[..4], out var year) && year is >= 1 and <= 9999)
        {
            return new DateOnly(year, 1, 1);
        }

        return null;
    }

    public static JsonElement? Object(this JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.Object
            ? property
            : null;
    }

    public static IEnumerable<JsonElement> Array(this JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.Array
            ? property.EnumerateArray()
            : [];
    }

    public static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    public static Uri BuildUri(Uri baseUri, string relativePath, IEnumerable<KeyValuePair<string, string?>>? query = null)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!baseUri.IsAbsoluteUri || !baseUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Provider base URI must use HTTPS.", nameof(baseUri));
        }

        var uri = new Uri(baseUri, relativePath.TrimStart('/'));
        var parameters = query?
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
            .Select(entry => $"{Uri.EscapeDataString(entry.Key)}={Uri.EscapeDataString(entry.Value!)}")
            .ToArray() ?? [];
        if (parameters.Length == 0)
        {
            return uri;
        }

        var builder = new UriBuilder(uri) { Query = string.Join('&', parameters) };
        return builder.Uri;
    }
}
