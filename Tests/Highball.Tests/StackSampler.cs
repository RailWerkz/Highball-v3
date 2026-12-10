using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Highball.Tests;

/// What a thread's doing, looked at from another: stopped a moment, its stack copied, and the methods its return addresses are in
/// found from what the runtime's said it's compiled.
public sealed unsafe class StackSampler : EventListener
{
    private const int StackBytes = 24576, ContextBytes = 1232;
    private readonly ConcurrentQueue<(ulong Start, uint Size, string Name)> _methods = new();
    private readonly nint _thread;
    private readonly byte* _stack = (byte*)NativeMemory.AlignedAlloc(StackBytes, 16), _context = (byte*)NativeMemory.AlignedAlloc(ContextBytes, 16);
    private readonly ulong _high;

    [DllImport("kernel32"), SuppressGCTransition] private static extern uint SuspendThread(nint thread);
    [DllImport("kernel32"), SuppressGCTransition] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32"), SuppressGCTransition] private static extern int GetThreadContext(nint thread, byte* context);
    [DllImport("ntdll"), SuppressGCTransition] private static extern void RtlMoveMemory(byte* to, byte* from, nint size);
    [DllImport("kernel32")] private static extern nint OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32")] private static extern void GetCurrentThreadStackLimits(out ulong low, out ulong high);

    /// Made on the thread to be looked at.
    public StackSampler()
    {
        _thread = OpenThread(0x4A, false, GetCurrentThreadId());
        GetCurrentThreadStackLimits(out _, out _high);
        // (The calls bound before they're needed with a thread stopped.)
        var dummy = new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true };
        dummy.Start();
        RtlMoveMemory(_stack, _context, 16);
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)(0x10 | 0x20));
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName?.StartsWith("MethodLoadVerbose") != true || e.Payload is not { } p)
            return;
        _methods?.Enqueue(((ulong)p[2]!, (uint)p[3]!, $"{((string)p[6]!).Split('.')[^1]}.{p[7]}"));
    }

    private ulong _rip, _rsp;

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private void Take()
    {
        *(uint*)(_context + 0x30) = 0x100003;
        SuspendThread(_thread);
        GetThreadContext(_thread, _context);
        _rsp = *(ulong*)(_context + 0x98);
        var size = _high - _rsp;
        RtlMoveMemory(_stack, (byte*)_rsp, (nint)(size > StackBytes ? StackBytes : size));
        ResumeThread(_thread);
    }

    public string Look()
    {
        NativeMemory.Clear(_stack, StackBytes);
        Take();
        _rip = *(ulong*)(_context + 0xF8);
        var map = _methods.ToArray();
        Array.Sort(map, (a, b) => a.Start.CompareTo(b.Start));
        string? Of(ulong at)
        {
            var (lo, hi) = (0, map.Length - 1);
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (map[mid].Start > at) hi = mid - 1;
                else if (map[mid].Start + map[mid].Size <= at) lo = mid + 1;
                else return map[mid].Name;
            }

            return null;
        }

        var module = System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
            .FirstOrDefault(m => _rip >= (ulong)m.BaseAddress && _rip < (ulong)m.BaseAddress + (ulong)m.ModuleMemorySize)?.ModuleName;
        var names = new List<string> { Of(_rip) ?? module ?? "?" };
        for (var k = 0; k < StackBytes / 8 && names.Count < 14; k++)
            if (Of(((ulong*)_stack)[k]) is { } name && names[^1] != name)
                names.Add(name);
        return string.Join(" < ", names);
    }
}
