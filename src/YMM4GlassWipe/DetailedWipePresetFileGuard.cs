// SPDX-License-Identifier: MPL-2.0

using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace YMM4GlassWipe;

/// <summary>プリセットDTOを作る前に、構造・文字列・版・件数を上限付きで検査します。</summary>
internal static class DetailedWipePresetFileGuard
{
    private const int ReadBufferBytes = 4096;
    private const int MaximumTokenBytes = WipeDataLimits.PresetCharacters;
    private static readonly IReadOnlyDictionary<Type, JsonTypeInfo> Shapes = CreateShapes();
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    public static void Validate(Stream source)
    {
        var buffer = new byte[ReadBufferBytes];
        var buffered = 0;
        var offset = 0L;
        var prefixChecked = false;
        var readerState = new JsonReaderState(new JsonReaderOptions { MaxDepth = 16 });
        var frames = new Stack<Frame>();
        var rootSeen = false;
        while (true)
        {
            var read = source.Read(buffer.AsSpan(buffered));
            buffered += read;
            var final = read == 0;
            if (!prefixChecked)
            {
                if (buffered < 3 && !final)
                    continue;
                if (buffered >= 3 && buffer.AsSpan(0, 3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }))
                {
                    buffer.AsSpan(3, buffered - 3).CopyTo(buffer);
                    buffered -= 3;
                    offset = 3;
                }
                prefixChecked = true;
            }

            var reader = new Utf8JsonReader(buffer.AsSpan(0, buffered), final, readerState);
            while (true)
            {
                RequireArrayEndAfterMaximum(buffer.AsSpan((int)reader.BytesConsumed,
                    buffered - (int)reader.BytesConsumed), frames);
                if (!reader.Read())
                    break;
                try
                {
                    ValidateToken(ref reader, offset, frames, ref rootSeen);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                {
                    // GetString/CopyStringの不正UTF-8・不正サロゲートも読込拒否へ揃える。
                    throw new JsonException("プリセットの文字列が不正です。", exception);
                }
            }

            var consumed = checked((int)reader.BytesConsumed);
            readerState = reader.CurrentState;
            offset += consumed;
            buffered -= consumed;
            buffer.AsSpan(consumed, buffered).CopyTo(buffer);
            if (final)
            {
                if (!rootSeen || frames.Count != 0)
                    throw Invalid();
                return;
            }

            if (buffered == buffer.Length)
            {
                if (buffer.Length >= MaximumTokenBytes + ReadBufferBytes)
                    throw Invalid();
                Array.Resize(ref buffer, Math.Min(buffer.Length * 2, MaximumTokenBytes + ReadBufferBytes));
            }
        }
    }

    private static void RequireArrayEndAfterMaximum(ReadOnlySpan<byte> remaining, Stack<Frame> frames)
    {
        if (!frames.TryPeek(out var frame) || !frame.IsArray ||
            frame.Count < DetailedWipeUserPresetStore.MaximumPresetCount)
            return;

        // 100件の後にコンマがあれば、次の長い文字列などが完結する前に拒否する。
        foreach (var value in remaining)
        {
            if (value == (byte)' ' || value == (byte)'\t' || value == (byte)'\r' || value == (byte)'\n')
                continue;
            if (value != (byte)']')
                throw Invalid();
            return;
        }
    }

    private static void ValidateToken(ref Utf8JsonReader reader, long offset,
        Stack<Frame> frames, ref bool rootSeen)
    {
        if (reader.TokenType == JsonTokenType.PropertyName)
        {
            if (!frames.TryPeek(out var frame) || frame.IsArray || frame.Pending is not null ||
                reader.ValueSpan.Length > 6 * 128)
                throw Invalid();
            var name = reader.GetString()!;
            if (!frame.Seen.Add(name) || !Shapes[frame.Type].Properties.Any(property => property.Name == name))
                throw Invalid();
            frame.Pending = Shapes[frame.Type].Properties.Single(property => property.Name == name);
            return;
        }

        if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
        {
            if (!frames.TryPop(out var frame) || frame.Pending is not null ||
                frame.IsArray != (reader.TokenType == JsonTokenType.EndArray))
                throw Invalid();
            if (!frame.IsArray && Shapes[frame.Type].Properties.Any(property =>
                    property.IsRequired && !frame.Seen.Contains(property.Name)))
                throw Invalid();
            if (frame.Type == typeof(DetailedWipePresetState) &&
                offset + reader.BytesConsumed - frame.Start > WipeDataLimits.PresetCharacters)
                throw Invalid();
            return;
        }

        Type type;
        string? propertyName = null;
        Type? parentType = null;
        if (!frames.TryPeek(out var parent))
        {
            if (rootSeen)
                throw Invalid();
            rootSeen = true;
            type = typeof(DetailedWipeUserPresetFile);
        }
        else if (parent.IsArray)
        {
            if (++parent.Count > DetailedWipeUserPresetStore.MaximumPresetCount)
                throw Invalid();
            type = typeof(DetailedWipeUserPreset);
        }
        else
        {
            var property = parent.Pending ?? throw Invalid();
            type = property.PropertyType;
            propertyName = property.Name;
            parentType = parent.Type;
            parent.Pending = null;
        }

        var nullableType = Nullable.GetUnderlyingType(type);
        if (reader.TokenType == JsonTokenType.Null)
        {
            if (type.IsValueType && nullableType is null)
                throw Invalid();
            return;
        }
        type = nullableType ?? type;
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            if (type != typeof(List<DetailedWipeUserPreset>))
                throw Invalid();
            frames.Push(new Frame(type, offset + reader.TokenStartIndex, isArray: true));
        }
        else if (reader.TokenType == JsonTokenType.StartObject)
        {
            if (!Shapes.ContainsKey(type))
                throw Invalid();
            frames.Push(new Frame(type, offset + reader.TokenStartIndex, isArray: false));
        }
        else if (type == typeof(string) && reader.TokenType == JsonTokenType.String)
        {
            ValidateString(ref reader, propertyName == "customPathData"
                ? WipeDataLimits.StrokeCharacters
                : DetailedWipeUserPresetStore.MaximumNameLength, trim: propertyName == "name");
        }
        else if (type == typeof(Guid) && reader.TokenType == JsonTokenType.String)
        {
            if (reader.ValueSpan.Length > 6 * 36 || !reader.TryGetGuid(out _))
                throw Invalid();
        }
        else if (type == typeof(bool) && reader.TokenType is JsonTokenType.True or JsonTokenType.False)
        {
        }
        else if (reader.TokenType == JsonTokenType.Number && reader.ValueSpan.Length <= 128)
        {
            if (type == typeof(int) || type.IsEnum)
            {
                if (!reader.TryGetInt32(out var number))
                    throw Invalid();
                if (propertyName == "dataSchemaVersion" &&
                    (parentType == typeof(DetailedWipeUserPresetFile) && number != DetailedWipeUserPresetFile.CurrentVersion ||
                     parentType == typeof(DetailedWipePresetState) && number != DetailedWipePresetState.CurrentVersion))
                    throw Invalid();
            }
            else if (type == typeof(long))
            {
                if (!reader.TryGetInt64(out _))
                    throw Invalid();
            }
            else if (type != typeof(double) || !reader.TryGetDouble(out _))
            {
                throw Invalid();
            }
        }
        else
        {
            throw Invalid();
        }
    }

    private static void ValidateString(ref Utf8JsonReader reader, int maximumCharacters, bool trim)
    {
        if (!reader.ValueIsEscaped)
        {
            if (StrictUtf8.GetCharCount(reader.ValueSpan) <= maximumCharacters)
                return;
            if (!trim)
                throw Invalid();
        }

        // 補正前の名前も、既存の単一tokenバッファ上限内で検査する。
        var capacity = trim ? reader.ValueSpan.Length : maximumCharacters;
        var characters = ArrayPool<char>.Shared.Rent(capacity);
        try
        {
            // 上限より大きな文字列を生成せず、エスケープ後のUTF-16文字数を確認する。
            var length = reader.CopyString(characters.AsSpan(0, capacity));
            if (trim && characters.AsSpan(0, length).Trim().Length > maximumCharacters)
                throw Invalid();
        }
        catch (ArgumentException)
        {
            throw Invalid();
        }
        finally
        {
            ArrayPool<char>.Shared.Return(characters);
        }
    }

    private static IReadOnlyDictionary<Type, JsonTypeInfo> CreateShapes()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        options.MakeReadOnly(populateMissingResolver: true);
        return new[]
        {
            typeof(DetailedWipeUserPresetFile), typeof(DetailedWipeUserPreset),
            typeof(DetailedWipePresetState), typeof(DetailedWipeAnimationState),
        }.ToDictionary(type => type, type => options.GetTypeInfo(type));
    }

    private static JsonException Invalid() => new("プリセットの構造・版・件数または個別容量が不正です。");

    private sealed class Frame(Type type, long start, bool isArray)
    {
        public Type Type { get; } = type;
        public long Start { get; } = start;
        public bool IsArray { get; } = isArray;
        public HashSet<string> Seen { get; } = new(StringComparer.Ordinal);
        public JsonPropertyInfo? Pending { get; set; }
        public int Count { get; set; }
    }
}
