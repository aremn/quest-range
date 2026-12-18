#include "pose_consumer.hpp"
#include <windows.h>
#include <atomic>
#include <cstring>

namespace qr {

PoseRingConsumer::~PoseRingConsumer() {
    Close();
}

void PoseRingConsumer::Close() {
    if (view_) {
        UnmapViewOfFile(view_);
        view_ = nullptr;
    }
    if (mapping_) {
        CloseHandle(static_cast<HANDLE>(mapping_));
        mapping_ = nullptr;
    }
    if (event_) {
        CloseHandle(static_cast<HANDLE>(event_));
        event_ = nullptr;
    }
}

bool PoseRingConsumer::EnsureMapped(int64_t nowQpc, int64_t qpcFreq) {
    if (view_) return true;
    if (qpcFreq > 0 && lastRetryQpc_ != 0 && (nowQpc - lastRetryQpc_) * 4 < qpcFreq) {
        return false; // Retry at most 4 Hz while Quest.exe is absent.
    }
    lastRetryQpc_ = nowQpc;

    HANDLE mapping = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, kPoseRingMappingName);
    if (!mapping) return false;
    HANDLE event = OpenEventW(SYNCHRONIZE, FALSE, kPoseEventName);
    void* view = event ? MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(PoseRingBuffer)) : nullptr;
    if (!view) {
        if (event) CloseHandle(event);
        CloseHandle(mapping);
        return false;
    }
    mapping_ = mapping;
    event_ = event;
    view_ = static_cast<PoseRingBuffer*>(view);
    return true;
}

bool PoseRingConsumer::TryReadLatest(PoseRingSlot& outSlot, int64_t nowQpc, int64_t qpcFreq) {
    if (!EnsureMapped(nowQpc, qpcFreq)) return false;

    if (view_->magic != kPoseRingMagic || view_->version != kPoseRingVersion) return false;
    if ((view_->flags & kFlagActive) == 0) return false;

    int64_t heartbeat = view_->heartbeatQpc;
    int64_t freq = view_->qpcFreq > 0 ? view_->qpcFreq : qpcFreq;
    if (freq > 0 && heartbeat > 0 && (nowQpc - heartbeat) * 2 > freq) return false;

    for (int attempt = 0; attempt < 4; ++attempt) {
        int64_t seq1 = view_->writeSeq;
        if (seq1 <= 0) return false;
        std::atomic_thread_fence(std::memory_order_acquire);
        const PoseRingSlot& src = view_->slots[static_cast<size_t>(seq1) & (kPoseRingSlots - 1)];
        std::memcpy(&outSlot, &src, sizeof(PoseRingSlot));
        std::atomic_thread_fence(std::memory_order_acquire);
        if (view_->writeSeq == seq1) return true;
    }
    return false;
}

bool PoseRingConsumer::WaitForPose(PoseRingSlot& outSlot, uint64_t lastFrameId, uint32_t timeoutMs, int64_t qpcFreq) {
    const uint64_t deadline = GetTickCount64() + timeoutMs;
    while (true) {
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        if (!TryReadLatest(outSlot, now.QuadPart, qpcFreq)) return false;
        uint64_t tick = GetTickCount64();
        // After the deadline the last pose repeats, so a stalled headset loop never freezes the game.
        if (outSlot.frameId != lastFrameId || tick >= deadline) return true;
        WaitForSingleObject(static_cast<HANDLE>(event_), static_cast<DWORD>(deadline - tick));
    }
}

void PoseRingConsumer::WriteTelemetry(uint64_t consumedFrameId, int64_t lastUs, int64_t p50Us, int64_t p95Us,
    uint32_t presentCount, NativeActiveMode mode) {
    if (!view_ || view_->magic != kPoseRingMagic || view_->version != kPoseRingVersion) return;
    view_->telemetry.lastConsumedFrameId = consumedFrameId;
    view_->telemetry.lastPoseToPresentUs = lastUs;
    view_->telemetry.p50PoseToPresentUs = p50Us;
    view_->telemetry.p95PoseToPresentUs = p95Us;
    view_->telemetry.presentCount = presentCount;
    view_->telemetry.activeMode = static_cast<uint32_t>(mode);
    std::atomic_thread_fence(std::memory_order_release);
}

} // namespace qr
