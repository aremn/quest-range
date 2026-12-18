using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace QuestRange;

// Shared memory with the DLL inside the isolated Dota copy. Native/src/pose_ring.hpp mirrors these layouts.

// Offset from the first-person camera at the hero's eye in Dota units, and a Source 2 QAngle in degrees.
[StructLayout(LayoutKind.Sequential)]
internal struct NativeEyeSlot
{
    public float OffsetX, OffsetY, OffsetZ;
    public float PitchDeg, YawDeg, RollDeg;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoseSlot
{
    public ulong FrameId;
    public long QpcPublished;
    public float FovDeg;
    public float Aspect;
    public NativeEyeSlot Left, Right;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativePoseTelemetry
{
    public ulong LastConsumedFrameId;
    public long LastPoseToPresentUs;
    public long P50PoseToPresentUs;
    public long P95PoseToPresentUs;
    public uint PresentCount;
    public uint ActiveMode;
    fixed uint reserved[6];
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeEyePair
{
    public ulong FrameId;
    public ulong FenceValue;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeEyeExport
{
    public const int Slots = 4;
    public uint Generation;
    public uint ConsumerPid;
    public uint Width, Height;
    public ulong Fence;
    public fixed ulong Textures[Slots];
    public NativeEyePair Pair0, Pair1, Pair2, Pair3;
    public int Reading;
    fixed uint reserved[3];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativePoseRingBuffer
{
    public uint Magic;
    public uint Version;
    public uint ProducerPid;
    public uint Flags;
    public long WriteSeq;
    public long HeartbeatQpc;
    public long QpcFreq;
    fixed ulong reserved[3];
    public NativePoseSlot Slot0, Slot1, Slot2, Slot3, Slot4, Slot5, Slot6, Slot7;
    public NativePoseTelemetry Telemetry;
    public NativeEyeExport Eyes;
}

// Publishes the poses of both eyes. Without the DLL on the other side nothing reads them.
internal sealed unsafe class NativePoseBridge : IDisposable
{
    const uint Magic = 0x51525052u; // 'QRPR'
    const uint Version = 2, Active = 1;

    readonly MemoryMappedFile file;
    readonly MemoryMappedViewAccessor view;
    readonly EventWaitHandle posted;
    readonly NativePoseRingBuffer* ring;
    ulong frameId;

    public NativePoseBridge(string suffix = "_v2")
    {
        if (sizeof(NativePoseRingBuffer) != 840)
            throw new InvalidOperationException($"NativePoseRingBuffer size mismatch: {sizeof(NativePoseRingBuffer)}");
        file = MemoryMappedFile.CreateOrOpen(@"Local\QuestRangePoseRing" + suffix, sizeof(NativePoseRingBuffer), MemoryMappedFileAccess.ReadWrite);
        view = file.CreateViewAccessor(0, sizeof(NativePoseRingBuffer), MemoryMappedFileAccess.ReadWrite);
        posted = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\QuestRangePose" + suffix);
        byte* start = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        ring = (NativePoseRingBuffer*)start;
        // The game may still hold this memory from an earlier run of Quest.exe.
        ring->Flags = 0;
        ring->Telemetry = default;
        ring->Eyes.Reading = -1;
        ring->QpcFreq = Stopwatch.Frequency;
        Volatile.Write(ref ring->WriteSeq, 0);
        Volatile.Write(ref ring->HeartbeatQpc, Stopwatch.GetTimestamp());
        ring->ProducerPid = (uint)Environment.ProcessId;
        ring->Version = Version;
        Volatile.Write(ref ring->Magic, Magic);
    }

    public NativeEyeExport* Eyes => &ring->Eyes;
    public NativePoseTelemetry Telemetry { get { Thread.MemoryBarrier(); return ring->Telemetry; } }

    // True once the DLL answers: this Dota renders both eyes itself.
    public bool Hooked => Volatile.Read(ref ring->Telemetry.PresentCount) != 0;

    public ulong Publish(in NativeEyeSlot left, in NativeEyeSlot right, float fovDeg, float aspect)
    {
        long now = Stopwatch.GetTimestamp(), next = ring->WriteSeq + 1;
        (&ring->Slot0)[next & 7] = new NativePoseSlot
        {
            FrameId = ++frameId, QpcPublished = now, FovDeg = fovDeg, Aspect = aspect, Left = left, Right = right
        };
        Thread.MemoryBarrier();
        Volatile.Write(ref ring->WriteSeq, next);
        Volatile.Write(ref ring->HeartbeatQpc, now);
        Volatile.Write(ref ring->Flags, Active);
        posted.Set();
        return frameId;
    }

    // Outside first person the game uses its own camera.
    public void Idle()
    {
        Volatile.Write(ref ring->Flags, 0);
        Volatile.Write(ref ring->HeartbeatQpc, Stopwatch.GetTimestamp());
    }

    public void Dispose()
    {
        Idle();
        posted.Set();
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        file.Dispose();
        posted.Dispose();
    }
}
