#pragma once
#include <cstdint>
#include <span>
#include <string>
#include <vector>

namespace qr {

struct FuncRange {
    uint32_t beginRva = 0;
    uint32_t endRva = 0;
    bool valid() const { return beginRva != 0 && endRva > beginRva; }
};

struct SectionInfo {
    std::string name;
    uint32_t virtualAddress = 0;
    uint32_t virtualSize = 0;
    uint32_t rawAddress = 0;
    uint32_t rawSize = 0;
};

// Unified view over either a loaded module in memory (mapped=true) or a raw PE file on disk (mapped=false).
class PeView {
public:
    bool InitFromMemory(const uint8_t* imageBase);
    bool InitFromFileBytes(std::span<const uint8_t> bytes);

    uint64_t ImageBase() const { return imageBaseVa_; }
    const uint8_t* RvaPtr(uint32_t rva, size_t minBytes = 1) const;
    uint32_t PtrToRva(const uint8_t* ptr) const;
    const SectionInfo* FindSection(const char* name) const;
    FuncRange FindFunctionContaining(uint32_t rva) const;

    // Finds unique enclosing .pdata function that executes a RIP-relative LEA to an exact null-terminated ASCII string.
    FuncRange FindUniqueFunctionByString(const char* asciiExact) const;

    // Finds unique enclosing .pdata function that references the vtable(s) of an RTTI class substring (MSVC x64 RTTI).
    FuncRange FindUniqueFunctionByRttiClass(const char* rttiSubstring) const;

    // Lists unique direct E8-rel32 callee function starts called within [range.beginRva, range.endRva).
    std::vector<FuncRange> DirectCallees(FuncRange range) const;

    // Searches for a byte pattern inside [range.beginRva, range.endRva).
    bool ContainsBytes(FuncRange range, std::span<const uint8_t> needle) const;

private:
    bool ParseHeaders();
    const uint8_t* base_ = nullptr;
    size_t size_ = 0;
    bool mapped_ = false;
    uint64_t imageBaseVa_ = 0;
    uint32_t pdataRva_ = 0;
    uint32_t pdataSize_ = 0;
    std::vector<SectionInfo> sections_;
};

struct EngineTargets {
    FuncRange addViewsSplitScreen; // CRenderingWorldSession::AddViewsToSceneSystemForSplitScreenSlot
    FuncRange renderCameraBuilder; // FUN_180251730: populates origin/angles/fov/aspect/near/far + off-center [+0x170..+0x17c]
    std::string error;
    bool ok() const { return addViewsSplitScreen.valid() && renderCameraBuilder.valid() && error.empty(); }
};

struct ClientTargets {
    FuncRange addViewsToSceneSystem; // client!loopmodegame.cpp::AddViewsToSceneSystem
    FuncRange drawDeferredLights;    // client!c_env_deferred_light.cpp::CDeferredLightObjectDesc::DrawArray
    std::string error;
    bool ok() const { return addViewsToSceneSystem.valid() && drawDeferredLights.valid() && error.empty(); }
};

EngineTargets ResolveEngine2Targets(const PeView& engine2);
ClientTargets ResolveClientTargets(const PeView& client);

} // namespace qr
