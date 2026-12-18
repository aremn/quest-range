using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace QuestRange;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeEyeSlot
{
    public float OffsetX, OffsetY, OffsetZ;
    public float PitchDeg, YawDeg, RollDeg;
    public float TanLeft, TanRight, TanUp, TanDown;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoseSlot
{
    public ulong FrameId;
    public long PredictedDisplayTime;
    public long QpcPublished;
    public float IpdMeters;
    public uint EyeMode;
    public float CenterPitchDeg;
    public float CenterYawDeg;
    public float CenterRollDeg;
    public float CenterFovDeg;
    public float HeadOffsetX, HeadOffsetY, HeadOffsetZ;
    public uint Reserved0;
    public NativeEyeSlot Eye0;
    public NativeEyeSlot Eye1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoseTelemetry
{
    public ulong LastConsumedFrameId;
    public long LastPoseToPresentUs;
    public long P50PoseToPresentUs;
    public long P95PoseToPresentUs;
    public uint PresentCount;
    public uint ActiveMode;
    public uint SimTick;
    public uint Reserved0, Reserved1, Reserved2, Reserved3, Reserved4;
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
    public ulong Reserved0, Reserved1, Reserved2;
    public NativePoseSlot Slot0, Slot1, Slot2, Slot3, Slot4, Slot5, Slot6, Slot7;
    public NativePoseTelemetry Telemetry;
}

// Publishes OpenXR head/eye poses into Local\QuestRangePoseRing_v1 for the isolated native stereo hook.
// Safe to run alongside the WGC fallback: if the native DLL is absent, writes stay in local shared memory at zero cost.
internal sealed unsafe class NativePoseBridge : IDisposable
{
    public const string MappingName = @"Local\QuestRangePoseRing_v1";
    public const uint Magic = 0x51525052u; // 'QRPR'
    public const uint Version = 1u;
    public const uint FlagActive = 1u << 0;
    public const uint FlagStereoRequested = 1u << 1;

    readonly MemoryMappedFile mmf;
    readonly MemoryMappedViewAccessor view;
    byte* ptr;
    ulong nextFrameId;

    public NativePoseBridge(string mappingName = MappingName)
    {
        if (Marshal.SizeOf<NativePoseRingBuffer>() != 1280)
            throw new InvalidOperationException($"NativePoseRingBuffer size mismatch: {Marshal.SizeOf<NativePoseRingBuffer>()}");

        mmf = MemoryMappedFile.CreateOrOpen(mappingName, 1280, MemoryMappedFileAccess.ReadWrite);
        view = mmf.CreateViewAccessor(0, 1280, MemoryMappedFileAccess.ReadWrite);
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        var buf = (NativePoseRingBuffer*)ptr;
        buf->Magic = Magic;
        buf->Version = Version;
        buf->ProducerPid = (uint)Environment.ProcessId;
        buf->Flags = 0;
        buf->QpcFreq = Stopwatch.Frequency;
        Volatile.Write(ref buf->WriteSeq, 0);
        Volatile.Write(ref buf->HeartbeatQpc, Stopwatch.GetTimestamp());
    }

    // Converts Quest Range (yawCCWFromNorthDeg, pitchDownDeg) to Source 2 QAngle (pitch, yawCCWFromEast, roll).
    // Quest Range yaw=0 looks North (+Y) and increases CCW; Source 2 QAngle.y=0 looks East (+X) and increases CCW.
    public static (float Pitch, float Yaw, float Roll) ToSource2Angles(float qrYawDeg, float qrPitchDeg, float rollDeg = 0)
    {
        float s2Yaw = ((90f + qrYawDeg) % 360f + 360f) % 360f;
        return (qrPitchDeg, s2Yaw, rollDeg);
    }

    public ulong PublishMono(float qrYawDeg, float qrPitchDeg, float rollDeg, long predictedDisplayTime,
        float fovDeg = 0, float headOffsetX = 0, float headOffsetY = 0, float headOffsetZ = 0, bool active = true)
    {
        var buf = (NativePoseRingBuffer*)ptr;
        long now = Stopwatch.GetTimestamp();
        if (!active)
        {
            Volatile.Write(ref buf->Flags, 0u);
            Volatile.Write(ref buf->HeartbeatQpc, now);
            return nextFrameId;
        }

        ulong frameId = ++nextFrameId;
        long nextSeq = Volatile.Read(ref buf->WriteSeq) + 1;
        int idx = (int)(nextSeq & 7);
        var (p, y, r) = ToSource2Angles(qrYawDeg, qrPitchDeg, rollDeg);

        NativePoseSlot slot = default;
        slot.FrameId = frameId;
        slot.PredictedDisplayTime = predictedDisplayTime;
        slot.QpcPublished = now;
        slot.IpdMeters = 0.064f;
        slot.EyeMode = 1;
        slot.CenterPitchDeg = p;
        slot.CenterYawDeg = y;
        slot.CenterRollDeg = r;
        slot.CenterFovDeg = fovDeg;
        slot.HeadOffsetX = headOffsetX;
        slot.HeadOffsetY = headOffsetY;
        slot.HeadOffsetZ = headOffsetZ;

        NativePoseSlot* slots = &buf->Slot0;
        slots[idx] = slot;
        Thread.MemoryBarrier();
        Volatile.Write(ref buf->WriteSeq, nextSeq);
        Volatile.Write(ref buf->Flags, FlagActive);
        Volatile.Write(ref buf->HeartbeatQpc, now);
        return frameId;
    }

    // Source 2 right vector from QAngle (pitch, yaw, roll) in degrees (+X east, +Y north, +Z up).
    public static (float X, float Y, float Z) Source2RightVector(float pitchDeg, float yawDeg, float rollDeg)
    {
        float p = pitchDeg * (MathF.PI / 180f);
        float y = yawDeg * (MathF.PI / 180f);
        float r = rollDeg * (MathF.PI / 180f);
        float sp = MathF.Sin(p), cp = MathF.Cos(p);
        float sy = MathF.Sin(y), cy = MathF.Cos(y);
        float sr = MathF.Sin(r), cr = MathF.Cos(r);
        return (
            -sr * sp * cy + cr * sy,
            -sr * sp * sy - cr * cy,
            -sr * cp);
    }

    public const float DotaUnitsPerMeter = 87.5f;

    public ulong PublishStereo(float qrYawDeg, float qrPitchDeg, float rollDeg, long predictedDisplayTime,
        float ipdMeters = 0.064f, float fovDeg = 0,
        float headOffsetX = 0, float headOffsetY = 0, float headOffsetZ = 0, bool active = true)
    {
        var buf = (NativePoseRingBuffer*)ptr;
        long now = Stopwatch.GetTimestamp();
        if (!active)
        {
            Volatile.Write(ref buf->Flags, 0u);
            Volatile.Write(ref buf->HeartbeatQpc, now);
            return nextFrameId;
        }

        ulong frameId = ++nextFrameId;
        long nextSeq = Volatile.Read(ref buf->WriteSeq) + 1;
        int idx = (int)(nextSeq & 7);
        var (p, y, r) = ToSource2Angles(qrYawDeg, qrPitchDeg, rollDeg);
        var (rx, ry, rz) = Source2RightVector(p, y, r);
        float halfIpdDota = ipdMeters * 0.5f * DotaUnitsPerMeter;

        NativePoseSlot slot = default;
        slot.FrameId = frameId;
        slot.PredictedDisplayTime = predictedDisplayTime;
        slot.QpcPublished = now;
        slot.IpdMeters = ipdMeters;
        slot.EyeMode = 2;
        slot.CenterPitchDeg = p;
        slot.CenterYawDeg = y;
        slot.CenterRollDeg = r;
        slot.CenterFovDeg = fovDeg;
        slot.HeadOffsetX = headOffsetX;
        slot.HeadOffsetY = headOffsetY;
        slot.HeadOffsetZ = headOffsetZ;

        slot.Eye0 = new NativeEyeSlot
        {
            OffsetX = -rx * halfIpdDota,
            OffsetY = -ry * halfIpdDota,
            OffsetZ = -rz * halfIpdDota,
            PitchDeg = p,
            YawDeg = y,
            RollDeg = r,
        };
        slot.Eye1 = new NativeEyeSlot
        {
            OffsetX = rx * halfIpdDota,
            OffsetY = ry * halfIpdDota,
            OffsetZ = rz * halfIpdDota,
            PitchDeg = p,
            YawDeg = y,
            RollDeg = r,
        };

        NativePoseSlot* slots = &buf->Slot0;
        slots[idx] = slot;
        Thread.MemoryBarrier();
        Volatile.Write(ref buf->WriteSeq, nextSeq);
        Volatile.Write(ref buf->Flags, FlagActive | FlagStereoRequested);
        Volatile.Write(ref buf->HeartbeatQpc, now);
        return frameId;
    }

    public NativePoseTelemetry ReadTelemetry()
    {
        var buf = (NativePoseRingBuffer*)ptr;
        Thread.MemoryBarrier();
        return buf->Telemetry;
    }

    public void Dispose()
    {
        if (ptr != null)
        {
            var buf = (NativePoseRingBuffer*)ptr;
            Volatile.Write(ref buf->Flags, 0u);
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            ptr = null;
        }
        view.Dispose();
        mmf.Dispose();
    }
}
