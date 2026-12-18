#pragma once
#include "pose_ring.hpp"
#include <cstdint>

namespace qr {

// Lock-free consumer for Local\QuestRangePoseRing_v1 (written by Quest.exe).
class PoseRingConsumer {
public:
    PoseRingConsumer() = default;
    ~PoseRingConsumer();

    PoseRingConsumer(const PoseRingConsumer&) = delete;
    PoseRingConsumer& operator=(const PoseRingConsumer&) = delete;

    // Attempts to open the named shared memory (throttled retry) and read the latest fresh pose.
    // Returns false if Quest.exe is not running, VR eye mode is inactive, or heartbeat is stale (>500 ms).
    bool TryReadLatest(PoseRingSlot& outSlot, int64_t nowQpc, int64_t qpcFreq);

    // Publishes pose->Present latency telemetry back into shared memory.
    void WriteTelemetry(uint64_t consumedFrameId, int64_t lastUs, int64_t p50Us, int64_t p95Us,
        uint32_t presentCount, NativeActiveMode mode);

    void Close();

private:
    bool EnsureMapped(int64_t nowQpc, int64_t qpcFreq);

    void* mapping_ = nullptr;
    PoseRingBuffer* view_ = nullptr;
    int64_t lastRetryQpc_ = 0;
};

} // namespace qr
