#include "pe_resolver.hpp"
#include "pose_consumer.hpp"
#include "safety.hpp"

#include <windows.h>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <vector>

namespace {

bool ReadFile(const std::filesystem::path& p, std::vector<uint8_t>& out) {
    std::ifstream f(p, std::ios::binary | std::ios::ate);
    if (!f) return false;
    auto sz = f.tellg();
    if (sz <= 0) return false;
    out.resize(static_cast<size_t>(sz));
    f.seekg(0);
    return static_cast<bool>(f.read(reinterpret_cast<char*>(out.data()), sz));
}

int g_failures = 0;

void Check(bool cond, const char* msg) {
    if (cond) {
        std::printf("PASS %s\n", msg);
    } else {
        std::printf("FAIL %s\n", msg);
        ++g_failures;
    }
}

} // namespace

int main(int argc, char** argv) {
    // 1. Safety gate unit tests (Rules 1 & 2).
    {
        auto r1 = qr::EvaluateSafety(
            L"C:\\Program Files (x86)\\Steam\\steamapps\\common\\dota 2 beta\\game\\bin\\win64\\dota2.exe",
            L"dota2.exe -insecure -dx11", true);
        Check(!r1.allowed, "safety rejects steamapps path even with -insecure and marker");

        auto r2 = qr::EvaluateSafety(
            L"C:\\Work\\out\\dota-copy\\dota\\game\\bin\\win64\\dota2.exe",
            L"dota2.exe -dx11 -tools", true);
        Check(!r2.allowed, "safety rejects isolated copy without -insecure");

        auto r3 = qr::EvaluateSafety(
            L"C:\\Work\\out\\dota-copy\\dota\\game\\bin\\win64\\dota2.exe",
            L"dota2.exe -insecure_fake -dx11", true);
        Check(!r3.allowed, "safety rejects substring -insecure_fake token");

        auto r4 = qr::EvaluateSafety(
            L"C:\\Work\\out\\dota-copy\\dota\\game\\bin\\win64\\dota2.exe",
            L"dota2.exe -insecure -dx11", false);
        Check(!r4.allowed, "safety rejects missing .qr_isolated_copy marker");

        auto r5 = qr::EvaluateSafety(
            L"C:\\Work\\out\\dota-copy\\dota\\game\\bin\\win64\\dota2.exe",
            L"dota2.exe -tools -insecure -dx11", true);
        Check(r5.allowed && r5.hasDx11, "safety accepts isolated copy + marker + -insecure + -dx11");
    }

    // 1b. PoseRingBuffer ABI & layout sanity checks (must match C# NativePoseBridge).
    {
        Check(sizeof(qr::PoseRingSlot) == 72 && sizeof(qr::PoseRingTelemetry) == 64
            && sizeof(qr::EyeExport) == 136 && sizeof(qr::PoseRingBuffer) == 840, "shared memory layout");
    }

    // 2. Dynamic PE64 resolver test against real copied engine2.dll & client.dll (no hardcoded RVAs).
    if (argc < 2) {
        std::printf("Usage: qr_resolver_test <copy_root>\n");
        return g_failures ? 1 : 0;
    }

    std::filesystem::path root(argv[1]);
    std::vector<uint8_t> engineBytes, clientBytes;
    Check(ReadFile(root / "game" / "bin" / "win64" / "engine2.dll", engineBytes), "read engine2.dll from copy");
    Check(ReadFile(root / "game" / "dota" / "bin" / "win64" / "client.dll", clientBytes), "read client.dll from copy");

    if (!engineBytes.empty()) {
        qr::PeView pe{};
        Check(pe.InitFromFileBytes(engineBytes), "parse engine2.dll PE64 headers");
        auto et = qr::ResolveEngine2Targets(pe);
        std::printf("  engine2!AddViewsToSceneSystemForSplitScreenSlot = RVA 0x%x..0x%x\n",
            et.addViewsSplitScreen.beginRva, et.addViewsSplitScreen.endRva);
        std::printf("  engine2!CRenderCameraBuilder                    = RVA 0x%x..0x%x\n",
            et.renderCameraBuilder.beginRva, et.renderCameraBuilder.endRva);
        if (!et.error.empty()) std::printf("  engine2 error: %s\n", et.error.c_str());
        Check(et.ok(), "resolve all engine2 targets dynamically");
        Check(et.addViewsSplitScreen.beginRva == 0x24cb10, "engine2 AddViewsSplitScreen matches Ghidra RVA 0x24cb10");
        Check(et.renderCameraBuilder.beginRva == 0x251730, "engine2 CRenderCameraBuilder matches Ghidra RVA 0x251730");
    }

    if (!clientBytes.empty()) {
        qr::PeView pe{};
        Check(pe.InitFromFileBytes(clientBytes), "parse client.dll PE64 headers");
        auto ct = qr::ResolveClientTargets(pe);
        std::printf("  client!loopmodegame::AddViewsToSceneSystem      = RVA 0x%x..0x%x\n",
            ct.addViewsToSceneSystem.beginRva, ct.addViewsToSceneSystem.endRva);
        if (!ct.error.empty()) std::printf("  client error: %s\n", ct.error.c_str());
        Check(ct.ok(), "resolve all client targets dynamically");
        Check(ct.addViewsToSceneSystem.beginRva == 0x1c81e40, "client AddViewsToSceneSystem matches Ghidra RVA 0x1c81e40");
        Check(ct.drawDeferredLights.beginRva == 0x1bb2550, "client CDeferredLightObjectDesc::DrawArray is at RVA 0x1bb2550");
    }

    std::printf("\nResult: %s (%d failures)\n", g_failures == 0 ? "ALL PASSED" : "FAILED", g_failures);
    return g_failures == 0 ? 0 : 1;
}
