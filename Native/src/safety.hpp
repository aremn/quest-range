#pragma once
#include <string>

namespace qr {

struct SafetyResult {
    bool allowed = false;
    bool hasDx11 = false;
    std::string reason;
    std::wstring copyRoot;
};

// Pure evaluation function (unit-testable offline).
SafetyResult EvaluateSafety(
    const std::wstring& exePath,
    const std::wstring& commandLine,
    bool markerFileExists);

// Live process check using GetModuleFileNameW, GetCommandLineW, and .qr_isolated_copy marker.
SafetyResult CheckProcessSafety();

} // namespace qr
