// SPDX-License-Identifier: MPL-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;

namespace YMM4GlassWipe;

internal static class WipeStrokeDocumentCodec
{
    public const string Prefix = "v2:";
    public const int MaximumEncodedLength = WipeDataLimits.StrokeCharacters;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        WriteIndented = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static string Encode(WipeStrokeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return TryEncode(document, out var encoded, out var error)
            ? encoded
            : throw new ArgumentException(error, nameof(document));
    }

    /// <summary>許容数を超える点を切り捨てず、保存・再読込できる候補だけを返します。</summary>
    public static bool TryEncode(WipeStrokeDocument? document, out string encoded, out string? error)
    {
        encoded = string.Empty;
        error = null;
        if (document is null || document.Strokes is null ||
            document.Strokes.Count > WipeStrokeDocument.MaximumStrokeCount ||
            document.Strokes.Any(stroke => stroke is null || stroke.Points is null ||
                stroke.Points.Count > WipeStrokeDocument.MaximumPointCountPerStroke ||
                stroke.Points.Any(point => point is null)))
        {
            error = "軌跡は64ストローク、各512点までです。直前の軌跡は変更していません。";
            return false;
        }

        var candidate = Prefix + JsonSerializer.Serialize(document.Sanitize(), JsonOptions);
        if (candidate.Length > MaximumEncodedLength)
        {
            error = "軌跡の保存容量を超えています。直前の軌跡は変更していません。";
            return false;
        }

        encoded = candidate;
        return true;
    }

    public static bool TryDecode(
        string? encoded,
        out WipeStrokeDocument document)
    {
        document = WipeStrokeDocument.CreateEmpty();
        if (string.IsNullOrWhiteSpace(encoded) ||
            encoded.Length > MaximumEncodedLength ||
            !encoded.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            // DTOを生成する前に要素数を確認し、小さな不正要素の大量生成を防ぐ。
            if (!HasBoundedElements(encoded.AsSpan(Prefix.Length)))
            {
                return false;
            }

            var decoded = JsonSerializer.Deserialize<WipeStrokeDocument>(
                encoded.AsSpan(Prefix.Length),
                JsonOptions);
            if (!IsValid(decoded))
            {
                return false;
            }

            document = decoded!.Sanitize();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private static bool HasBoundedElements(ReadOnlySpan<char> json)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(json)];
        Encoding.UTF8.GetBytes(json, bytes);
        var reader = new Utf8JsonReader(bytes);
        var strokes = 0;
        var points = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartObject && reader.CurrentDepth == 2)
            {
                if (++strokes > WipeStrokeDocument.MaximumStrokeCount)
                    return false;
                points = 0;
            }
            else if (reader.TokenType == JsonTokenType.StartObject && reader.CurrentDepth == 4 &&
                     ++points > WipeStrokeDocument.MaximumPointCountPerStroke)
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsValid(WipeStrokeDocument? document)
    {
        if (document is null ||
            document.DataSchemaVersion != WipeStrokeDocument.CurrentVersion ||
            document.Strokes is null ||
            document.Strokes.Count > WipeStrokeDocument.MaximumStrokeCount)
        {
            return false;
        }

        foreach (var stroke in document.Strokes)
        {
            if (stroke is null ||
                stroke.Points is null ||
                stroke.Points.Count > WipeStrokeDocument.MaximumPointCountPerStroke ||
                stroke.Points.Any(point => point is null || !point.IsFinite))
            {
                return false;
            }
        }

        return true;
    }
}
