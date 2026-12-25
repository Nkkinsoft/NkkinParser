using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace NkkinParser;

/// <summary>
/// A high-performance arena allocator that manages memory slabs.
/// Specifically designed for NativeAOT and low-allocation scenarios.
/// </summary>
public sealed unsafe class ArenaAllocator : IDisposable
{
    private const int DefaultSlabSize = 1024 * 64; // 64KB
    private readonly List<IntPtr> _slabs = new();
    private byte* _currentSlab;
    private int _offset;
    private int _slabSize;

    // Opt-in: when false (the default), AllocateManaged/Dispose behave exactly as before -
    // every call allocates a fresh managed object and Dispose only frees unmanaged slabs.
    // When true, Dispose() returns this parse's DOM node objects to a shared, process-wide
    // pool instead of discarding them, and AllocateManaged rents from that pool first. This
    // is what makes "near-zero allocation" literally true across repeated parse/dispose
    // cycles rather than merely batching disposal of freshly `new`'d objects.
    //
    // WARNING: with pooling enabled, the parsed Document tree (and everything reachable from
    // it - Elements, Text, Comment, Doctype nodes) must not be read or held after the owning
    // HtmlParser is disposed. Disposal can hand those exact objects to a later, unrelated
    // parse, which will silently overwrite them.
    private readonly bool _pooling;

    private const int MaxPooledPerType = 8192;
    private static readonly ConcurrentDictionary<Type, NodePool> _pools = new();

    // ConcurrentBag.Count is O(threads) and takes locks, so the size is tracked separately.
    private sealed class NodePool
    {
        public readonly ConcurrentBag<object> Bag = new();
        public int Count;
    }

    private bool _disposed;

    /// <summary>Creates an arena.</summary>
    /// <param name="slabSize">Size in bytes of each unmanaged slab.</param>
    /// <param name="enablePooling">See the remarks on <see cref="HtmlParser"/>'s <c>enableNodePooling</c>.</param>
    public ArenaAllocator(int slabSize = DefaultSlabSize, bool enablePooling = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slabSize);
        _slabSize = slabSize;
        _pooling = enablePooling;
        // Nothing is allocated up front: the parser itself never asks for unmanaged memory, and
        // without pooling there is no reason to remember the nodes it creates. Allocating (and
        // zeroing) a 64 KB native slab plus a 4,096-slot tracking array on every construction made
        // a tiny parse cost ~39 KB of managed garbage and a 64 KB memset.
        // No native memory yet, so nothing for the finalizer to do until a slab exists.
        GC.SuppressFinalize(this);
    }

    private void AllocateNewSlab()
    {
        if (_slabs.Count == 0) GC.ReRegisterForFinalize(this); // native memory now needs the safety net
        IntPtr ptr = Marshal.AllocHGlobal(_slabSize);
        _currentSlab = (byte*)ptr;
        _slabs.Add(ptr);
        _offset = 0;

        // Zero out memory using hardware intrinsics if available
        ZeroMemory(_currentSlab, (nuint)_slabSize);
    }

    /// <summary>Allocates zeroed, 8-byte-aligned unmanaged memory for one <typeparamref name="T"/>. Freed on <see cref="Dispose"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T* Allocate<T>() where T : unmanaged
    {
        int size = sizeof(T);
        // Align to 8 bytes for performance
        int alignedSize = (size + 7) & ~7;

        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_currentSlab == null || _offset + alignedSize > _slabSize)
        {
            if (alignedSize > _slabSize)
            {
                // For very large objects, allocate a custom slab
                if (_slabs.Count == 0) GC.ReRegisterForFinalize(this);
                IntPtr largePtr = Marshal.AllocHGlobal(alignedSize);
                _slabs.Add(largePtr);
                ZeroMemory((void*)largePtr, (nuint)alignedSize);
                return (T*)largePtr;
            }
            AllocateNewSlab();
        }

        T* result = (T*)(_currentSlab + _offset);
        _offset += alignedSize;
        return result;
    }

    // Only used with pooling: the nodes this arena handed out, returned to the pool on Dispose.
    private readonly List<object[]> _managedSlabs = new();
    private int _managedOffset;
    private object[]? _currentManagedSlab;

    // `new T()` on a reference type goes through Activator.CreateInstance<T>(), which is several times
    // slower than a direct constructor call. The node types the parser creates by the hundred thousand
    // get a direct `new`; the type tests are cheap, and fold away once this is inlined into a caller.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Create<T>() where T : class, new()
    {
        if (typeof(T) == typeof(Element)) return Unsafe.As<T>(new Element());
        if (typeof(T) == typeof(Text)) return Unsafe.As<T>(new Text());
        if (typeof(T) == typeof(Comment)) return Unsafe.As<T>(new Comment());
        if (typeof(T) == typeof(Document)) return Unsafe.As<T>(new Document());
        if (typeof(T) == typeof(Doctype)) return Unsafe.As<T>(new Doctype());
        if (typeof(T) == typeof(ProcessingInstruction)) return Unsafe.As<T>(new ProcessingInstruction());
        return new T();
    }

    /// <summary>Creates a managed object. With pooling enabled, built-in DOM nodes are rented and returned on disposal; other types are always created fresh.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T AllocateManaged<T>() where T : class, new()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Only DOM nodes have a reset contract. Arbitrary user objects must be new instances;
        // returning them through the process-wide pool would expose a previous caller's state.
        if (!_pooling || !typeof(Node).IsAssignableFrom(typeof(T))) return Create<T>();

        if (_currentManagedSlab == null || _managedOffset >= _currentManagedSlab.Length)
        {
            // Start small and grow: most documents have far fewer than 4,096 nodes.
            int size = _currentManagedSlab == null ? 256 : Math.Min(_currentManagedSlab.Length * 2, 4096);
            _currentManagedSlab = new object[size];
            _managedSlabs.Add(_currentManagedSlab);
            _managedOffset = 0;
        }

        T obj = TryRent<T>() ?? Create<T>();
        _currentManagedSlab[_managedOffset++] = obj;
        return obj;
    }

    private static T? TryRent<T>() where T : class, new()
    {
        // Nodes are reset when returned (see Dispose), so a rented one is already clean.
        if (_pools.TryGetValue(typeof(T), out var pool) && pool.Bag.TryTake(out var obj))
        {
            Interlocked.Decrement(ref pool.Count);
            return (T)obj;
        }
        return null;
    }

    /// <summary>Frees the unmanaged slabs and, when pooling is enabled, returns this parse's nodes to the shared pool.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        FreeSlabs();

        if (_pooling)
        {
            foreach (var slab in _managedSlabs)
            {
                for (int i = 0; i < slab.Length; i++)
                {
                    var obj = slab[i];
                    if (obj == null) break; // slabs fill front-to-back; only the last slab can be partial

                    var pool = _pools.GetOrAdd(obj.GetType(), static _ => new NodePool());
                    // Reserve capacity atomically before publishing the node. Otherwise concurrent
                    // returns can exceed the limit, or a rent can decrement before the count rises.
                    if (Interlocked.Increment(ref pool.Count) > MaxPooledPerType)
                    {
                        Interlocked.Decrement(ref pool.Count);
                        continue;
                    }

                    // Reset now, not on rent: a pooled node must not keep its old subtree,
                    // text and attribute buffers alive while it sits in the pool.
                    ((Node)obj).ResetForPool();
                    pool.Bag.Add(obj);
                }
            }
        }
        _managedSlabs.Clear();
        _currentManagedSlab = null;
        _managedOffset = 0;
        GC.SuppressFinalize(this);
    }

    // Safety net: an arena that is never disposed must not leak its unmanaged slabs forever.
    // (Pooling is skipped here; only native memory is reclaimed.)
    /// <summary>Frees any unmanaged slabs if the arena was never disposed.</summary>
    ~ArenaAllocator() => FreeSlabs();

    private void FreeSlabs()
    {
        foreach (var ptr in _slabs)
            Marshal.FreeHGlobal(ptr);
        _slabs.Clear();
        _currentSlab = null;
        _offset = 0;
    }

    // Hardware-accelerated memory zeroing using AVX2/SSE2 when available
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ZeroMemory(void* destination, nuint byteCount)
    {
        if (byteCount == 0) return;

        // Use Vector256 (AVX2) for 32-byte chunks when available
        if (Vector256.IsHardwareAccelerated && byteCount >= 32)
        {
            var zero = Vector256<byte>.Zero;
            nuint offset = 0;
            while (offset + 32 <= byteCount)
            {
                zero.Store((byte*)destination + offset);
                offset += 32;
            }
            // Handle remaining bytes
            if (offset < byteCount)
            {
                Unsafe.InitBlock((byte*)destination + offset, 0, (uint)(byteCount - offset));
            }
            return;
        }

        // Fallback to Vector128 (SSE2) for 16-byte chunks
        if (Vector128.IsHardwareAccelerated && byteCount >= 16)
        {
            var zero = Vector128<byte>.Zero;
            nuint offset = 0;
            while (offset + 16 <= byteCount)
            {
                zero.Store((byte*)destination + offset);
                offset += 16;
            }
            if (offset < byteCount)
            {
                Unsafe.InitBlock((byte*)destination + offset, 0, (uint)(byteCount - offset));
            }
            return;
        }

        // Scalar fallback
        Unsafe.InitBlock(destination, 0, (uint)byteCount);
    }

    // Hardware-accelerated memory copy using AVX2/SSE2 when available
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CopyMemory(void* destination, void* source, nuint byteCount)
    {
        if (byteCount == 0) return;

        if (Vector256.IsHardwareAccelerated && byteCount >= 32)
        {
            nuint offset = 0;
            while (offset + 32 <= byteCount)
            {
                var chunk = Vector256.Load((byte*)source + offset);
                chunk.Store((byte*)destination + offset);
                offset += 32;
            }
            if (offset < byteCount)
            {
                Unsafe.CopyBlock((byte*)destination + offset, (byte*)source + offset, (uint)(byteCount - offset));
            }
            return;
        }

        if (Vector128.IsHardwareAccelerated && byteCount >= 16)
        {
            nuint offset = 0;
            while (offset + 16 <= byteCount)
            {
                var chunk = Vector128.Load((byte*)source + offset);
                chunk.Store((byte*)destination + offset);
                offset += 16;
            }
            if (offset < byteCount)
            {
                Unsafe.CopyBlock((byte*)destination + offset, (byte*)source + offset, (uint)(byteCount - offset));
            }
            return;
        }

        Unsafe.CopyBlock(destination, source, (uint)byteCount);
    }
}