using System.Buffers;

namespace Toy3D.Core.Serialization;

public sealed partial class ObjectSerializer
{
    // Keep the document segmented until a caller actually needs an owned byte array.
    // Each write has a private lease, including nested calls from property accessors.
    internal sealed class DocumentBuffer(int limit) : IBufferWriter<byte>, IDisposable
    {
        private readonly List<(byte[] Data, int Used)> _blocks = [];
        private int _length;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
            if (_blocks.Count != 0)
            {
                var (data, used) = _blocks[^1];
                if (data.Length - used >= Math.Max(1, sizeHint)) return data.AsMemory(used);
            }

            // Utf8JsonWriter reserves space for worst-case escaping and a minimum growth chunk.
            // Enforce the exact limit on Advance, even for a collection written as one property.
            if (sizeHint > 6L * (limit - _length) + 4096 || sizeHint > Array.MaxLength)
                throw new InvalidDataException("Object document exceeds byte limit.");
            int request = Math.Min(limit - _length, _blocks.Count == 0 ? 4096 : 65536);
            var next = ArrayPool<byte>.Shared.Rent(Math.Max(Math.Max(1, request), sizeHint));
            _blocks.Add((next, 0));
            return next;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public void Advance(int count)
        {
            if (count == 0) return;
            var (data, used) = _blocks[^1];
            if ((uint)count > (uint)(data.Length - used)) throw new ArgumentOutOfRangeException(nameof(count));
            if (count > limit - _length) throw new InvalidDataException("Object document exceeds byte limit.");
            _blocks[^1] = (data, used + count);
            _length += count;
        }

        public byte[] ToArray(byte[]? reusable)
        {
            var result = reusable?.Length == _length ? reusable : GC.AllocateUninitializedArray<byte>(_length);
            int offset = 0;
            foreach (var (data, used) in _blocks)
            {
                data.AsSpan(0, used).CopyTo(result.AsSpan(offset));
                offset += used;
            }
            return result;
        }

        public bool Matches(ReadOnlySpan<byte> expected)
        {
            if (expected.Length != _length) return false;
            foreach (var (data, used) in _blocks)
            {
                if (!data.AsSpan(0, used).SequenceEqual(expected[..used])) return false;
                expected = expected[used..];
            }
            return true;
        }

        public void WriteTo(Action<ReadOnlySpan<byte>> append)
        {
            foreach (var (data, used) in _blocks) append(data.AsSpan(0, used));
        }

        public void Dispose()
        {
            foreach (var (data, _) in _blocks) ArrayPool<byte>.Shared.Return(data, clearArray: true);
            _blocks.Clear();
            _length = 0;
        }
    }
}
