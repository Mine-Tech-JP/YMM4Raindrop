// SPDX-License-Identifier: MPL-2.0

namespace YMM4GlassWipe;

/// <summary>文字列の容量と保存ファイルのUTF-8容量を別々に制限します。</summary>
internal static class WipeDataLimits
{
    // 最大32,768点の数値、isFiniteと構造を含む保守的な見積もりは3,736,422文字。
    public const int StrokeCharacters = 4 * 1024 * 1024;

    // 軌跡内の引用符のエスケープと設定を含めた見積もり5,441,039文字を収める。
    public const int PresetCharacters = 8 * 1024 * 1024;
    public const int ExchangeCharacters = 8 * 1024 * 1024;
    public const int PresetFileBytes = 128 * 1024 * 1024;
}
