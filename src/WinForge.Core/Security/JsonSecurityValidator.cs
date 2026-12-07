using System.Text;
using System.Text.Json;

namespace WinForge.Core.Security;

/// <summary>
/// Provides fail-closed structural JSON validation helpers shared across verification modules.
/// Returns <c>true</c> on duplicate property names, malformed JSON text, or excessive depth.
/// </summary>
public static class JsonSecurityValidator
{
    public static bool HasDuplicatePropertyNames(ReadOnlySpan<byte> utf8Bytes, int maxDepth)
    {
        if (utf8Bytes.StartsWith(Encoding.UTF8.Preamble))
            utf8Bytes = utf8Bytes[3..];

        try
        {
            var reader = new Utf8JsonReader(utf8Bytes, new JsonReaderOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = maxDepth
            });

            var objectPropertySets = new Stack<HashSet<string>>();
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        objectPropertySets.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        if (objectPropertySets.Count > 0)
                            objectPropertySets.Pop();
                        break;
                    case JsonTokenType.PropertyName:
                        if (!TryReadString(ref reader, out string name) || !objectPropertySets.Peek().Add(name))
                            return true;
                        break;
                    case JsonTokenType.String:
                        if (!TryReadString(ref reader, out _))
                            return true;
                        break;
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static bool TryReadString(ref Utf8JsonReader reader, out string value)
    {
        try
        {
            // The caller has established the token kind. GetString can still reject malformed Unicode.
            value = reader.GetString()!;
            return true;
        }
        catch (InvalidOperationException)
        {
            value = string.Empty;
            return false;
        }
    }
}
