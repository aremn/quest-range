#include "pe_resolver.hpp"
#include <windows.h>
#include <algorithm>
#include <cstring>
#include <set>
#include <unordered_set>

namespace qr {

bool PeView::InitFromMemory(const uint8_t* imageBase) {
    if (!imageBase) return false;
    base_ = imageBase;
    mapped_ = true;
    return ParseHeaders();
}

bool PeView::InitFromFileBytes(std::span<const uint8_t> bytes) {
    if (bytes.size() < sizeof(IMAGE_DOS_HEADER)) return false;
    base_ = bytes.data();
    size_ = bytes.size();
    mapped_ = false;
    return ParseHeaders();
}

bool PeView::ParseHeaders() {
    sections_.clear();
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base_);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
    if (!mapped_ && static_cast<size_t>(dos->e_lfanew) + sizeof(IMAGE_NT_HEADERS64) > size_) return false;

    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base_ + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return false;

    if (mapped_) {
        size_ = nt->OptionalHeader.SizeOfImage;
        imageBaseVa_ = reinterpret_cast<uint64_t>(base_);
    } else {
        imageBaseVa_ = nt->OptionalHeader.ImageBase;
    }

    const auto& exc = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXCEPTION];
    pdataRva_ = exc.VirtualAddress;
    pdataSize_ = exc.Size;

    const auto* sec = IMAGE_FIRST_SECTION(nt);
    for (uint16_t i = 0; i < nt->FileHeader.NumberOfSections; ++i) {
        SectionInfo s{};
        char nameBuf[9] = {};
        std::memcpy(nameBuf, sec[i].Name, 8);
        s.name = nameBuf;
        s.virtualAddress = sec[i].VirtualAddress;
        s.virtualSize = sec[i].Misc.VirtualSize;
        s.rawAddress = sec[i].PointerToRawData;
        s.rawSize = sec[i].SizeOfRawData;
        sections_.push_back(std::move(s));
    }
    return true;
}

const SectionInfo* PeView::FindSection(const char* name) const {
    for (const auto& s : sections_) {
        if (s.name == name) return &s;
    }
    return nullptr;
}

const uint8_t* PeView::RvaPtr(uint32_t rva, size_t minBytes) const {
    if (mapped_) {
        if (static_cast<size_t>(rva) + minBytes > size_) return nullptr;
        return base_ + rva;
    }
    for (const auto& s : sections_) {
        if (rva >= s.virtualAddress && rva < s.virtualAddress + s.rawSize) {
            uint32_t off = (rva - s.virtualAddress) + s.rawAddress;
            if (static_cast<size_t>(off) + minBytes <= size_) {
                return base_ + off;
            }
            return nullptr;
        }
    }
    return nullptr;
}

uint32_t PeView::PtrToRva(const uint8_t* ptr) const {
    if (!ptr || ptr < base_) return 0;
    size_t delta = static_cast<size_t>(ptr - base_);
    if (mapped_) {
        return delta < size_ ? static_cast<uint32_t>(delta) : 0;
    }
    for (const auto& s : sections_) {
        if (delta >= s.rawAddress && delta < static_cast<size_t>(s.rawAddress) + s.rawSize) {
            return static_cast<uint32_t>(delta - s.rawAddress + s.virtualAddress);
        }
    }
    return 0;
}

FuncRange PeView::FindFunctionContaining(uint32_t rva) const {
    if (pdataRva_ == 0 || pdataSize_ < 12) return {};
    const uint32_t count = pdataSize_ / 12;
    const uint8_t* pdata = RvaPtr(pdataRva_, pdataSize_);
    if (!pdata) return {};

    int64_t lo = 0;
    int64_t hi = static_cast<int64_t>(count) - 1;
    while (lo <= hi) {
        int64_t mid = (lo + hi) >> 1;
        uint32_t beg = 0, end = 0, unwindRva = 0;
        std::memcpy(&beg, pdata + mid * 12, 4);
        std::memcpy(&end, pdata + mid * 12 + 4, 4);
        std::memcpy(&unwindRva, pdata + mid * 12 + 8, 4);
        if (rva < beg) hi = mid - 1;
        else if (rva >= end) lo = mid + 1;
        else {
            // Follow MSVC x64 UNW_FLAG_CHAININFO (0x04) back to the primary RUNTIME_FUNCTION entry.
            uint32_t maxEnd = end;
            for (int depth = 0; depth < 8 && unwindRva != 0; ++depth) {
                const uint8_t* ui = RvaPtr(unwindRva, 4);
                if (!ui) break;
                uint8_t flags = static_cast<uint8_t>(ui[0] >> 3);
                if ((flags & 0x04) == 0) break; // UNW_FLAG_CHAININFO
                uint8_t countOfCodes = ui[2];
                uint32_t alignedCodes = (static_cast<uint32_t>(countOfCodes) + 1u) & ~1u;
                uint32_t chainOff = 4u + alignedCodes * 2u;
                const uint8_t* chained = RvaPtr(unwindRva + chainOff, 12);
                if (!chained) break;
                std::memcpy(&beg, chained, 4);
                std::memcpy(&end, chained + 4, 4);
                std::memcpy(&unwindRva, chained + 8, 4);
                if (end > maxEnd) maxEnd = end;
            }
            return {beg, maxEnd};
        }
    }
    return {};
}

FuncRange PeView::FindUniqueFunctionByString(const char* asciiExact) const {
    const auto* text = FindSection(".text");
    if (!text) return {};
    const size_t needleLen = std::strlen(asciiExact);
    if (needleLen == 0) return {};

    // Collect RVAs of exact null-terminated occurrences of asciiExact across non-.text sections.
    std::unordered_set<uint32_t> strRvas;
    for (const auto& sec : sections_) {
        if (sec.name == ".text") continue;
        uint32_t spanLen = mapped_ ? std::min(sec.virtualSize, sec.rawSize ? sec.rawSize : sec.virtualSize) : sec.rawSize;
        const uint8_t* p = RvaPtr(sec.virtualAddress, spanLen);
        if (!p || spanLen <= needleLen) continue;
        for (uint32_t i = 0; i + needleLen < spanLen; ++i) {
            if (p[i] == static_cast<uint8_t>(asciiExact[0]) &&
                (i == 0 || p[i - 1] == 0) &&
                p[i + needleLen] == 0 &&
                std::memcmp(p + i, asciiExact, needleLen) == 0) {
                strRvas.insert(sec.virtualAddress + i);
            }
        }
    }
    if (strRvas.empty()) return {};

    // Scan .text for 48/4C 8D (LEA reg, [RIP+disp32]).
    const uint32_t tLen = mapped_ ? std::min(text->virtualSize, text->rawSize ? text->rawSize : text->virtualSize) : text->rawSize;
    const uint8_t* tPtr = RvaPtr(text->virtualAddress, tLen);
    if (!tPtr || tLen < 7) return {};

    std::set<uint32_t> funcStarts;
    FuncRange found{};
    for (uint32_t i = 0; i + 7 <= tLen; ++i) {
        uint8_t op0 = tPtr[i];
        if ((op0 == 0x48 || op0 == 0x4C) && tPtr[i + 1] == 0x8D && (tPtr[i + 2] & 0xC7) == 0x05) {
            int32_t disp = 0;
            std::memcpy(&disp, tPtr + i + 3, 4);
            uint32_t curRva = text->virtualAddress + i;
            uint32_t tgt = curRva + 7u + static_cast<uint32_t>(disp);
            if (strRvas.contains(tgt)) {
                FuncRange fr = FindFunctionContaining(curRva);
                if (fr.valid()) {
                    funcStarts.insert(fr.beginRva);
                    found = fr;
                }
            }
        }
    }

    if (funcStarts.size() != 1) return {};
    return found;
}

FuncRange PeView::FindUniqueFunctionByRttiClass(const char* rttiSubstring) const {
    const auto* text = FindSection(".text");
    const auto* rdata = FindSection(".rdata");
    const auto* data = FindSection(".data");
    if (!text || !rdata || !data) return {};
    const size_t subLen = std::strlen(rttiSubstring);
    if (subLen == 0) return {};

    // 1. Find TypeDescriptor RVAs in .data (".?AV..." containing rttiSubstring; TD starts 16 bytes before ".?AV").
    std::unordered_set<uint32_t> tdRvas;
    uint32_t dLen = mapped_ ? std::min(data->virtualSize, data->rawSize ? data->rawSize : data->virtualSize) : data->rawSize;
    const uint8_t* dPtr = RvaPtr(data->virtualAddress, dLen);
    if (!dPtr) return {};

    for (uint32_t i = 16; i + subLen < dLen; ++i) {
        if (dPtr[i] == static_cast<uint8_t>(rttiSubstring[0]) &&
            std::memcmp(dPtr + i, rttiSubstring, subLen) == 0) {
            // Walk back up to 256 bytes to find ".?AV"
            uint32_t backLimit = (i > 256) ? (i - 256) : 16;
            for (uint32_t j = i; j >= backLimit; --j) {
                if (dPtr[j] == '.' && dPtr[j + 1] == '?' && dPtr[j + 2] == 'A' && dPtr[j + 3] == 'V') {
                    if (j >= 16) tdRvas.insert(data->virtualAddress + j - 16);
                    break;
                }
                if (j == backLimit) break;
            }
        }
    }
    if (tdRvas.empty()) return {};

    // 2. Find CompleteObjectLocators in .rdata: sig==1 at col+0, pTypeDescriptor (RVA) at col+12, pSelf (RVA) at col+20.
    std::unordered_set<uint64_t> colVas;
    uint32_t rLen = mapped_ ? std::min(rdata->virtualSize, rdata->rawSize ? rdata->rawSize : rdata->virtualSize) : rdata->rawSize;
    const uint8_t* rPtr = RvaPtr(rdata->virtualAddress, rLen);
    if (!rPtr || rLen < 24) return {};

    for (uint32_t i = 0; i + 24 <= rLen; i += 4) {
        uint32_t sig = 0, td = 0, self = 0;
        std::memcpy(&sig, rPtr + i, 4);
        if (sig != 1) continue;
        std::memcpy(&td, rPtr + i + 12, 4);
        if (!tdRvas.contains(td)) continue;
        std::memcpy(&self, rPtr + i + 20, 4);
        uint32_t colRva = rdata->virtualAddress + i;
        if (self == colRva) {
            colVas.insert(imageBaseVa_ + colRva);
        }
    }
    if (colVas.empty()) return {};

    // 3. Find vtable RVAs in .rdata: qword at vt-8 equals colVa.
    std::unordered_set<uint32_t> vtRvas;
    for (uint32_t i = 0; i + 16 <= rLen; i += 8) {
        uint64_t val = 0;
        std::memcpy(&val, rPtr + i, 8);
        if (colVas.contains(val)) {
            vtRvas.insert(rdata->virtualAddress + i + 8);
        }
    }
    if (vtRvas.empty()) return {};

    // 4. Scan .text for LEA reg, [RIP+disp32] pointing to any vtable RVA.
    const uint32_t tLen = mapped_ ? std::min(text->virtualSize, text->rawSize ? text->rawSize : text->virtualSize) : text->rawSize;
    const uint8_t* tPtr = RvaPtr(text->virtualAddress, tLen);
    if (!tPtr || tLen < 7) return {};

    std::set<uint32_t> funcStarts;
    FuncRange found{};
    for (uint32_t i = 0; i + 7 <= tLen; ++i) {
        uint8_t op0 = tPtr[i];
        if ((op0 == 0x48 || op0 == 0x4C) && tPtr[i + 1] == 0x8D && (tPtr[i + 2] & 0xC7) == 0x05) {
            int32_t disp = 0;
            std::memcpy(&disp, tPtr + i + 3, 4);
            uint32_t curRva = text->virtualAddress + i;
            uint32_t tgt = curRva + 7u + static_cast<uint32_t>(disp);
            if (vtRvas.contains(tgt)) {
                FuncRange fr = FindFunctionContaining(curRva);
                if (fr.valid()) {
                    funcStarts.insert(fr.beginRva);
                    found = fr;
                }
            }
        }
    }

    if (funcStarts.size() != 1) return {};
    return found;
}

std::vector<FuncRange> PeView::DirectCallees(FuncRange range) const {
    std::vector<FuncRange> out;
    if (!range.valid()) return out;
    const auto* text = FindSection(".text");
    if (!text) return out;
    const uint32_t textStart = text->virtualAddress;
    const uint32_t textEnd = text->virtualAddress +
        (mapped_ ? std::min(text->virtualSize, text->rawSize ? text->rawSize : text->virtualSize) : text->rawSize);

    const uint32_t len = range.endRva - range.beginRva;
    const uint8_t* p = RvaPtr(range.beginRva, len);
    if (!p || len < 5) return out;

    std::set<uint32_t> seen;
    for (uint32_t i = 0; i + 5 <= len; ++i) {
        if (p[i] == 0xE8) {
            int32_t rel = 0;
            std::memcpy(&rel, p + i + 1, 4);
            uint32_t tgt = range.beginRva + i + 5u + static_cast<uint32_t>(rel);
            if (tgt < textStart || tgt >= textEnd) continue;
            FuncRange fr = FindFunctionContaining(tgt);
            if (fr.valid()) {
                if (fr.beginRva == tgt && seen.insert(fr.beginRva).second) {
                    out.push_back(fr);
                }
            } else {
                // Leaf x64 functions have no .pdata entry; inspect a bounded window.
                if (seen.insert(tgt).second) {
                    out.push_back({tgt, std::min(tgt + 192u, textEnd)});
                }
            }
        }
    }
    return out;
}

bool PeView::ContainsBytes(FuncRange range, std::span<const uint8_t> needle) const {
    if (!range.valid() || needle.empty()) return false;
    const uint32_t len = range.endRva - range.beginRva;
    if (len < needle.size()) return false;
    const uint8_t* p = RvaPtr(range.beginRva, len);
    if (!p) return false;
    for (uint32_t i = 0; i + needle.size() <= len; ++i) {
        if (p[i] == needle[0] && std::memcmp(p + i, needle.data(), needle.size()) == 0) {
            return true;
        }
    }
    return false;
}

EngineTargets ResolveEngine2Targets(const PeView& engine2) {
    EngineTargets out{};
    out.addViewsSplitScreen = engine2.FindUniqueFunctionByRttiClass("AddViewsToSceneSystemForSplitScreenSlot");
    if (!out.addViewsSplitScreen.valid()) {
        out.error = "engine2: failed to uniquely resolve AddViewsToSceneSystemForSplitScreenSlot via RTTI";
        return out;
    }

    // Walk depth-2 direct callees from AddViewsToSceneSystemForSplitScreenSlot to locate CRenderCameraBuilder (FUN_180251730).
    // Structural fingerprint: stores -1.0f (0xBF800000) to [rcx+0x28] and [rcx+0x2C] AND writes off-center bounds at +0x170/+0x174/+0x178/+0x17C.
    static constexpr uint8_t kNegOneAt28[] = {0xC7, 0x41, 0x28, 0x00, 0x00, 0x80, 0xBF};
    static constexpr uint8_t kNegOneAt2C[] = {0xC7, 0x41, 0x2C, 0x00, 0x00, 0x80, 0xBF};
    static constexpr uint8_t kOffCenter170[] = {0x70, 0x01, 0x00, 0x00};
    static constexpr uint8_t kOffCenter17C[] = {0x7C, 0x01, 0x00, 0x00};

    std::set<uint32_t> candidates;
    FuncRange matched{};
    auto checkFn = [&](FuncRange f) {
        if (engine2.ContainsBytes(f, kNegOneAt28) &&
            engine2.ContainsBytes(f, kNegOneAt2C) &&
            engine2.ContainsBytes(f, kOffCenter170) &&
            engine2.ContainsBytes(f, kOffCenter17C)) {
            candidates.insert(f.beginRva);
            matched = f;
        }
    };

    for (const auto& c1 : engine2.DirectCallees(out.addViewsSplitScreen)) {
        checkFn(c1);
        for (const auto& c2 : engine2.DirectCallees(c1)) {
            checkFn(c2);
        }
    }

    if (candidates.size() != 1) {
        out.error = "engine2: failed to uniquely resolve CRenderCameraBuilder (found " + std::to_string(candidates.size()) + ")";
        return out;
    }
    out.renderCameraBuilder = matched;
    return out;
}

ClientTargets ResolveClientTargets(const PeView& client) {
    ClientTargets out{};
    out.addViewsToSceneSystem = client.FindUniqueFunctionByString("AddViewsToSceneSystem");
    if (!out.addViewsToSceneSystem.valid()) {
        out.error = "client: failed to uniquely resolve loopmodegame::AddViewsToSceneSystem";
        return out;
    }
    out.drawDeferredLights = client.FindUniqueFunctionByString("CDeferredLightObjectDesc::DrawArray");
    if (!out.drawDeferredLights.valid()) {
        out.error = "client: failed to uniquely resolve CDeferredLightObjectDesc::DrawArray";
        return out;
    }
    return out;
}

} // namespace qr
