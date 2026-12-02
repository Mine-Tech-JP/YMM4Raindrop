// SPDX-License-Identifier: MPL-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace YMM4GlassWipe;

internal sealed class DetailedWipePresetExchangeState
{
    public const int CurrentVersion = 1;

    [JsonRequired]
    public int DataSchemaVersion { get; set; } = CurrentVersion;

    public WipePathInputMode PathInputMode { get; set; }

    [JsonRequired]
    public DetailedWipePresetState State { get; set; } = new();

    public bool CanSavePath { get; set; }

    public DetailedWipePresetScope? ApplyScope { get; set; }

    // この交換値はJsonIgnoreのGUI用プロパティだけで使い、プロジェクトやプリセットへ保存しない。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RequestId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ApplySucceeded { get; set; }
}

internal static class DetailedWipePresetExchangeCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static string EncodeSnapshot(
        WipePathInputMode pathInputMode,
        DetailedWipePresetState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryEncodeSnapshot(pathInputMode, state, null, null, out var encoded)
            ? encoded
            : throw new ArgumentException("現在のプリセット設定が不正または容量超過です。", nameof(state));
    }

    public static bool TryEncodeSnapshot(WipePathInputMode pathInputMode, DetailedWipePresetState? state,
        Guid? requestId, bool? applySucceeded, out string encoded)
    {
        encoded = string.Empty;
        if (state is null)
            return false;
        var canSavePath =
            WipePathInputModeCompatibility.Normalize(pathInputMode) ==
                WipePathInputMode.StrokeCollection &&
            WipeStrokeDocumentCodec.TryDecode(state.CustomPathData, out _);
        if (!TrySanitizeSnapshot(state, out var sanitized))
        {
            return false;
        }

        return TrySerialize(
            new DetailedWipePresetExchangeState
            {
                PathInputMode = WipePathInputModeCompatibility.Normalize(pathInputMode),
                State = sanitized,
                CanSavePath = canSavePath,
                RequestId = requestId,
                ApplySucceeded = applySucceeded,
            },
            out encoded);
    }

    public static string EncodeApply(
        DetailedWipePresetScope scope,
        DetailedWipePresetState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryEncodeApply(scope, state, null, out var encoded)
            ? encoded
            : throw new ArgumentException("適用するプリセット設定が不正または容量超過です。", nameof(state));
    }

    public static bool TryEncodeApply(DetailedWipePresetScope scope, DetailedWipePresetState? state,
        Guid? requestId, out string encoded)
    {
        encoded = string.Empty;
        if (state is null || !DetailedWipePresetScopePolicy.IsValid(scope) ||
            !state.TrySanitize(scope, out var sanitized))
        {
            return false;
        }

        return TrySerialize(
            new DetailedWipePresetExchangeState
            {
                PathInputMode = WipePathInputMode.StrokeCollection,
                State = sanitized,
                CanSavePath = DetailedWipePresetScopePolicy.IncludesPath(scope),
                ApplyScope = scope,
                RequestId = requestId,
            },
            out encoded);
    }

    public static bool TryDecode(
        string? encoded,
        out DetailedWipePresetExchangeState exchange)
    {
        exchange = new DetailedWipePresetExchangeState();
        if (string.IsNullOrWhiteSpace(encoded) ||
            encoded.Length > WipeDataLimits.ExchangeCharacters)
        {
            return false;
        }

        try
        {
            var decoded = JsonSerializer.Deserialize<DetailedWipePresetExchangeState>(
                encoded,
                JsonOptions);
            if (decoded is null ||
                decoded.DataSchemaVersion != DetailedWipePresetExchangeState.CurrentVersion ||
                decoded.State is null ||
                decoded.ApplyScope is { } applyScope &&
                    !DetailedWipePresetScopePolicy.IsValid(applyScope))
            {
                return false;
            }

            var canSavePath = decoded.CanSavePath &&
                WipePathInputModeCompatibility.Normalize(decoded.PathInputMode) ==
                    WipePathInputMode.StrokeCollection &&
                WipeStrokeDocumentCodec.TryDecode(decoded.State.CustomPathData, out _);
            DetailedWipePresetState sanitized;
            var sanitizedSuccessfully = decoded.ApplyScope is { } decodedScope
                ? decoded.State.TrySanitize(decodedScope, out sanitized)
                : TrySanitizeSnapshot(decoded.State, out sanitized);
            if (!sanitizedSuccessfully)
            {
                return false;
            }

            exchange = new DetailedWipePresetExchangeState
            {
                PathInputMode = WipePathInputModeCompatibility.Normalize(decoded.PathInputMode),
                State = sanitized,
                CanSavePath = canSavePath,
                ApplyScope = decoded.ApplyScope,
                RequestId = decoded.RequestId,
                ApplySucceeded = decoded.ApplySucceeded,
            };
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

    private static bool TrySerialize(DetailedWipePresetExchangeState exchange, out string encoded)
    {
        var candidate = JsonSerializer.Serialize(exchange, JsonOptions);
        encoded = candidate.Length <= WipeDataLimits.ExchangeCharacters ? candidate : string.Empty;
        return encoded.Length != 0;
    }

    private static bool TrySanitizeSnapshot(
        DetailedWipePresetState state,
        out DetailedWipePresetState sanitized)
    {
        if (state.TrySanitize(DetailedWipePresetScope.All, out sanitized))
        {
            return true;
        }

        if (!state.TrySanitize(DetailedWipePresetScope.Brush, out sanitized))
        {
            return false;
        }

        state.CopyOutsideDropletPhysicsTo(sanitized);
        sanitized.OutsideDropletAmount = OutsideDropletSettings.SanitizeAmountPercent(
            state.OutsideDropletAmount ?? OutsideDropletSettings.DefaultAmountPercent);
        sanitized.OutsideDropletSize = OutsideDropletSettings.SanitizeSizePercent(
            state.OutsideDropletSize ?? OutsideDropletSettings.DefaultSizePercent);
        sanitized.OutsideDropletStrength = OutsideDropletSettings.SanitizeStrengthPercent(
            state.OutsideDropletStrength ?? OutsideDropletSettings.DefaultStrengthPercent);
        sanitized.OutsideDropletSeed = OutsideDropletSettings.SanitizeSeedValue(
            state.OutsideDropletSeed ?? OutsideDropletSettings.DefaultSeed);
        sanitized.OutsideDropletDeformWithSurface =
            state.OutsideDropletDeformWithSurface ?? true;
        sanitized.OutsideDropletFallEnabled =
            state.OutsideDropletFallEnabled ?? false;
        sanitized.OutsideDropletMergeEnabled =
            state.DataSchemaVersion <
                DetailedWipePresetState.OutsideDropletMergeIntroducedVersion
                ? OutsideDropletSettings.DefaultMergeEnabled
                : state.OutsideDropletMergeEnabled ??
                    OutsideDropletSettings.DefaultMergeEnabled;
        sanitized.OutsideDropletRainEnabled =
            state.DataSchemaVersion < DetailedWipePresetState.OutsideDropletRainIntroducedVersion
                ? OutsideDropletSettings.DefaultRainEnabled
                : state.OutsideDropletRainEnabled ?? OutsideDropletSettings.DefaultRainEnabled;
        sanitized.OutsideDropletRainStartSeconds =
            state.DataSchemaVersion < DetailedWipePresetState.OutsideDropletRainIntroducedVersion
                ? OutsideDropletSettings.DefaultRainStartSeconds
                : OutsideDropletSettings.SanitizeRainStartSeconds(state.OutsideDropletRainStartSeconds ?? OutsideDropletSettings.DefaultRainStartSeconds);
        sanitized.OutsideDropletRainDurationSeconds =
            state.DataSchemaVersion < DetailedWipePresetState.OutsideDropletRainIntroducedVersion
                ? OutsideDropletSettings.DefaultRainDurationSeconds
                : OutsideDropletSettings.SanitizeRainDurationSeconds(state.OutsideDropletRainDurationSeconds ?? OutsideDropletSettings.DefaultRainDurationSeconds);
        sanitized.OutsideDropletFallingRatio =
            OutsideDropletSettings.SanitizeFallingRatioPercent(
                state.OutsideDropletFallingRatio ??
                OutsideDropletSettings.DefaultFallingRatioPercent);
        sanitized.OutsideDropletFallSpeed =
            OutsideDropletSettings.SanitizeFallSpeedPercent(
                state.OutsideDropletFallSpeed ??
                OutsideDropletSettings.DefaultFallSpeedPercent);
        sanitized.OutsideDropletFallFrequency =
            OutsideDropletSettings.SanitizeFallFrequencyPercent(
                state.OutsideDropletFallFrequency ??
                OutsideDropletSettings.DefaultFallFrequencyPercent);
        sanitized.OutsideDropletTrailLength =
            OutsideDropletSettings.SanitizeTrailLengthPercent(
                state.OutsideDropletTrailLength ??
                OutsideDropletSettings.DefaultTrailLengthPercent);
        sanitized.OutsideDropletAppearance =
            state.DataSchemaVersion <
                DetailedWipePresetState.OutsideDropletAppearanceIntroducedVersion
                ? OutsideDropletAppearanceCompatibility.LegacyMigrationDefault
                : OutsideDropletSettings.SanitizeAppearance(
                    state.OutsideDropletAppearance ??
                    OutsideDropletAppearanceCompatibility.Default);
        sanitized.OutsideDropletOutlineOpacity =
            state.DataSchemaVersion < DetailedWipePresetState.OutsideDropletOutlineOpacityIntroducedVersion
                ? OutsideDropletSettings.DefaultOutlineOpacityPercent
                : OutsideDropletSettings.SanitizeOutlineOpacityPercent(
                    state.OutsideDropletOutlineOpacity ?? OutsideDropletSettings.DefaultOutlineOpacityPercent);
        return true;
    }
}
