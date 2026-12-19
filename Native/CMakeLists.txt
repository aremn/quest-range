cmake_minimum_required(VERSION 3.24)
project(QuestRangeNativeStereo LANGUAGES C CXX ASM_MASM)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

if(NOT MSVC OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "QuestRangeNativeStereo requires MSVC x64.")
endif()

include(FetchContent)
FetchContent_Declare(
    minhook
    GIT_REPOSITORY https://github.com/TsudaKageyu/minhook.git
    GIT_TAG        v1.3.4
    GIT_SHALLOW    TRUE
)
FetchContent_MakeAvailable(minhook)

# Shared core library (safety + dynamic PE64 resolver + logging + pose ring) used by both DLL and offline tests.
add_library(qr_core STATIC
    src/log.cpp
    src/safety.cpp
    src/pe_resolver.cpp
    src/pose_consumer.cpp
)
target_include_directories(qr_core PUBLIC src)
target_compile_definitions(qr_core PUBLIC WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE)
target_link_libraries(qr_core PUBLIC shell32)

# Stage 1 proxy DLL: amd_ags_x64.dll (PE export-forwards all 38 exports to amd_ags_x64_orig.dll).
# Loaded directly by rendersystemdx11.dll from the copy's bin/win64 (never shadowed by System32, never clashes with RenderDoc).
add_library(qr_stereo SHARED
    src/dllmain.cpp
    src/ags_exports.cpp
    src/hooks_observe.cpp
    src/eye_exporter.cpp
)
target_include_directories(qr_stereo PRIVATE ${minhook_SOURCE_DIR}/include)
target_link_libraries(qr_stereo PRIVATE qr_core minhook d3d11 dxgi d3dcompiler)
set_target_properties(qr_stereo PROPERTIES
    OUTPUT_NAME "amd_ags_x64"
    SUFFIX ".dll"
)

# Offline verification test executable (runs without launching Dota).
add_executable(qr_resolver_test
    tests/resolver_test.cpp
)
target_link_libraries(qr_resolver_test PRIVATE qr_core)

# Stands in for Dota when Checks tests the shared eye pairs.
add_executable(qr_eyes_test
    tests/eyes_test.cpp
    src/eye_exporter.cpp
)
target_link_libraries(qr_eyes_test PRIVATE qr_core d3d11 dxgi d3dcompiler)
