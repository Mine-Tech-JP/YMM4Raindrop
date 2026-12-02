// SPDX-License-Identifier: MPL-2.0

using System.IO;
using System.Text.Json;

namespace YMM4GlassWipe;

/// <summary>保存ファイルやJSON全文字列を作らず、出力するUTF-8 bytesを上限付きで計数します。</summary>
internal static class JsonSizeCounter
{
    public static bool TryMeasure<T>(T value, JsonSerializerOptions options, int maximumBytes, out long byteCount)
    {
        using var counter = new CountingStream(maximumBytes);
        try
        {
            JsonSerializer.Serialize(counter, value, options);
            byteCount = counter.Count;
            return true;
        }
        catch (SizeExceededException)
        {
            byteCount = 0;
            return false;
        }
    }

    private sealed class SizeExceededException : IOException { }

    private sealed class CountingStream(int maximumBytes) : Stream
    {
        public long Count { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Count;
        public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) => Add(count);
        public override void Write(ReadOnlySpan<byte> buffer) => Add(buffer.Length);
        private void Add(int count)
        {
            if (count > maximumBytes - Count)
                throw new SizeExceededException();
            Count += count;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
