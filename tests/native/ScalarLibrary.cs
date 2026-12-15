using System;
using System.Runtime.InteropServices;

// The record owner is converted before any of its callers are available.
public readonly struct Header
{
    public byte Version { get; }
    readonly int id;
    public Header(int id) { Version = 1; this.id = id; }
}

public sealed class Checker
{
    readonly byte[] expected;
    public Checker(byte[] expected) { this.expected = expected; }
    bool Same(ReadOnlySpan<byte> bytes) => bytes.SequenceEqual(expected);
    public bool Check<T>(in T value) where T : unmanaged =>
        Same(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in value, 1)));
    public bool Forward<T>(in T value) where T : unmanaged => Check(in value);
}
