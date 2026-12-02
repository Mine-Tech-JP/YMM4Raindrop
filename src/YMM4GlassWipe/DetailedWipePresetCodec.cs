// SPDX-License-Identifier: MPL-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace YMM4GlassWipe;

internal static class DetailedWipePresetCodec
{
    public const int MaximumEncodedLength = WipeDataLimits.PresetCharacters;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static string Encode(DetailedWipePresetState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryEncode(state, out var encoded, out var error)
            ? encoded
            : throw new ArgumentException(error, nameof(state));
    }

    public static bool TryEncode(DetailedWipePresetState? state, out string encoded, out string? error)
    {
        encoded = string.Empty;
        error = null;
        if (state is null || !state.TrySanitize(out var sanitized))
        {
            error = "詳細軌跡プリセットが不正です。";
            return false;
        }
        var candidate = JsonSerializer.Serialize(sanitized, JsonOptions);
        if (candidate.Length > MaximumEncodedLength)
        {
            error = "詳細軌跡プリセットの容量上限を超えています。";
            return false;
        }
        encoded = candidate;
        return true;
    }

    public static bool TryDecode(string? encoded, out DetailedWipePresetState state)
    {
        state = new DetailedWipePresetState();
        if (string.IsNullOrWhiteSpace(encoded) || encoded.Length > MaximumEncodedLength)
        {
            return false;
        }

        try
        {
            var decoded = JsonSerializer.Deserialize<DetailedWipePresetState>(encoded, JsonOptions);
            return decoded is not null && decoded.TrySanitize(out state);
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
}
