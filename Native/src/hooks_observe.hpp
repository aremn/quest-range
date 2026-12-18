#pragma once
#include <windows.h>

namespace qr {

// Waits for engine2.dll, client.dll, and rendersystemdx11.dll, resolves all Stage 1 targets dynamically,
// and installs observation-only hooks (all-or-nothing per safety rule 7).
bool InstallObservationHooks();
void RemoveObservationHooks();

} // namespace qr
