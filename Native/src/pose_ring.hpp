#pragma once
#include <cstddef>
#include <cstdint>

// Shared memory between Quest.exe and the DLL inside the isolated Dota copy. Quest/NativePoseBridge.cs mirrors it.
namespace qr {

inline constexpr wchar_t kPoseRingMappingName[] = L"Local\\QuestRangePoseRing_v2";
inline constexpr wchar_t kPoseEventName[] = L"Local\\QuestRangePose_v2"; // Set after every new pose.
inline constexpr uint32_t kPoseRingMagic = 0x51525052u; // 'QRPR'
inline constexpr uint32_t kPoseRingVersion = 2u;
inline constexpr uint32_t kPoseRingSlots = 8u;
inline constexpr uint32_t kEyePairSlots = 4u;

enum PoseRingFlags : uint32_t {
    kFlagActive = 1u << 0, // First person is on: render both eyes from the poses below.
};

enum NativeActiveMode : uint32_t {
    kModePassive = 0,
    kModeObserve = 1,
    kModeStereo = 3,
};

struct EyeSlot {
    float offsetDota[3]; // From the first-person camera that Panorama holds at the hero's eye, in Dota units.
    float anglesDeg[3];  // Source 2 QAngle (pitch, yaw, roll).
};
static_assert(sizeof(EyeSlot) == 24, "EyeSlot layout must match C#");

struct PoseRingSlot {
    uint64_t frameId;
    int64_t qpcPublished;
    float tanX; // Tangents of the half width and half height that both eyes need.
    float tanY; // The game renders at least this much. The exact image follows the window shape.
    EyeSlot eyes[2];
};
static_assert(sizeof(PoseRingSlot) == 72, "PoseRingSlot layout must match C#");

struct PoseRingTelemetry {
    uint64_t lastConsumedFrameId;
    int64_t lastPoseToPresentUs;
    int64_t p50PoseToPresentUs;
    int64_t p95PoseToPresentUs;
    uint32_t presentCount;
    uint32_t activeMode;
    uint32_t reserved[6];
};
static_assert(sizeof(PoseRingTelemetry) == 64, "PoseRingTelemetry layout must match C#");

// The fence value is written before frameId. frameId 0 marks a slot that is being rewritten.
struct EyePairSlot {
    volatile uint64_t frameId;
    volatile uint64_t fenceValue;
};

struct EyeExport {
    volatile uint32_t generation; // Bumps after the handles below change.
    uint32_t consumerPid;         // The process these handle values belong to.
    uint32_t width;
    uint32_t height;
    uint64_t fence;
    uint64_t textures[kEyePairSlots]; // R8G8B8A8_UNORM arrays of two: left, right.
    EyePairSlot slots[kEyePairSlots];
    volatile int32_t reading; // Written by Quest.exe: the slot it copies from, or -1.
    uint32_t reserved[3];
};
static_assert(sizeof(EyeExport) == 136, "EyeExport layout must match C#");

struct PoseRingBuffer {
    uint32_t magic;
    uint32_t version;
    uint32_t producerPid;
    volatile uint32_t flags;
    volatile int64_t writeSeq;
    volatile int64_t heartbeatQpc;
    int64_t qpcFreq;
    uint64_t reserved[3];
    PoseRingSlot slots[kPoseRingSlots];
    PoseRingTelemetry telemetry;
    EyeExport eyes;
};
static_assert(offsetof(PoseRingBuffer, slots) == 64, "PoseRingBuffer header must be 64 bytes");
static_assert(offsetof(PoseRingBuffer, telemetry) == 640, "Telemetry offset must match C#");
static_assert(offsetof(PoseRingBuffer, eyes) == 704, "EyeExport offset must match C#");
static_assert(sizeof(PoseRingBuffer) == 840, "PoseRingBuffer total size must match C#");

} // namespace qr
