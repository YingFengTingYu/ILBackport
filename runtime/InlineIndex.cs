#if !NATIVE_SPANS && !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace ILBackport
{
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public sealed class InlineIndexAttribute : System.Attribute
    {
        public string Original { get; }
        public int Count { get; }
        public InlineIndexAttribute(string original, int count) { Original = original; Count = count; }
    }

    // Only integer state crosses a slice. The owner is always a managed
    // reference in the caller's frame, never an address in this struct.
    public struct InlineRange
    {
        readonly int offset;
        public int Length { get; }
        public bool IsEmpty => Length == 0;

        public InlineRange(int count) : this(0, count)
        {
            if (count < 0) throw new System.ArgumentOutOfRangeException();
        }
        InlineRange(int start, int count) { offset = start; Length = count; }

        public int Index(int index)
        {
            if ((uint)index >= (uint)Length) throw new System.IndexOutOfRangeException();
            return offset + index;
        }

        public InlineRange Slice(int start)
        {
            if ((uint)start > (uint)Length) throw new System.ArgumentOutOfRangeException();
            return new InlineRange(offset + start, Length - start);
        }

        public InlineRange Slice(int start, int count)
        {
            if ((uint)start > (uint)Length || (uint)count > (uint)(Length - start))
                throw new System.ArgumentOutOfRangeException();
            return new InlineRange(offset + start, count);
        }
    }
}
#endif
