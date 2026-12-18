#pragma once
#include <cstddef>
#include <cstdint>

namespace qr {

inline constexpr wchar_t kPoseRingMappingName[] = L"Local\\QuestRangePoseRing_v1";
inline constexpr uint32_t kPoseRingMagic = 0x51525052u; // 'QRPR'
inline constexpr uint32_t kPoseRingVersion = 1u;
inline constexpr uint32_t kPoseRingSlots = 8u;

enum PoseRingFlags : uint32_t {
    kFlagActive = 1u << 0,          // First-person VR view is active (override camera)
    kFlagStereoRequested = 1u << 1, // Request dual-eye stereo render (Stage 3+)
};

enum NativeActiveMode : uint32_t {
    kModePassive = 0,
    kModeObserve = 1,
    kModeMonoOverride = 2,
    kModeStereo = 3,
};

struct EyeSlot {
    float offsetDota[3]; // Eye translation from hero eye anchor in Dota units (x, y, z)
    float anglesDeg[3];  // Source 2 QAngle (pitch, yaw, roll) in degrees
    float tanLeft;       // OpenXR asymmetric FOV tangents
    float tanRight;
    float tanUp;
    float tanDown;
};
static_assert(sizeof(EyeSlot) == 40, "EyeSlot layout must match C#");

struct PoseRingSlot {
    uint64_t frameId;
    int64_t predictedDisplayTime;
    int64_t qpcPublished;
    float ipdMeters;
    uint32_t eyeMode;          // 0=off, 1=mono_center, 2=stereo_pair
    float centerPitchDeg;      // Source 2 QAngle pitch (+down, -up)
    float centerYawDeg;        // Source 2 QAngle yaw (0=+X east, 90=+Y north)
    float centerRollDeg;       // Source 2 QAngle roll
    float centerFovDeg;        // <= 0 keeps engine FOV
    float headOffsetDota[3];   // 6DoF offset from hero eye anchor in Dota units
    uint32_t reserved0;
    EyeSlot eyes[2];
};
static_assert(sizeof(PoseRingSlot) == 144, "PoseRingSlot layout must match C#");

struct PoseRingTelemetry {
    uint64_t lastConsumedFrameId;
    int64_t lastPoseToPresentUs;
    int64_t p50PoseToPresentUs;
    int64_t p95PoseToPresentUs;
    uint32_t presentCount;
    uint32_t activeMode;
    uint32_t simTick;
    uint32_t reserved[5];
};
static_assert(sizeof(PoseRingTelemetry) == 64, "PoseRingTelemetry layout must match C#");

struct PoseRingBuffer {
    uint32_t magic;
    uint32_t version;
    uint32_t producerPid;
    uint32_t flags;
    volatile int64_t writeSeq;
    volatile int64_t heartbeatQpc;
    int64_t qpcFreq;
    uint64_t reserved[3];
    PoseRingSlot slots[kPoseRingSlots];
    PoseRingTelemetry telemetry;
};
static_assert(offsetof(PoseRingBuffer, slots) == 64, "PoseRingBuffer header must be 64 bytes");
static_assert(offsetof(PoseRingBuffer, telemetry) == 64 + 8 * 144, "Telemetry offset must match C#");
static_assert(sizeof(PoseRingBuffer) == 1280, "PoseRingBuffer total size must match C#");

} // namespace qr
