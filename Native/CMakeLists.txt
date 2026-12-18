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

# Shared core library (safety + dynamic PE64 resolver + logging) used by both DLL and offline tests.
add_library(qr_core STATIC
    src/log.cpp
    src/safety.cpp
    src/pe_resolver.cpp
)
target_include_directories(qr_core PUBLIC src)
target_compile_definitions(qr_core PUBLIC WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE)
target_link_libraries(qr_core PUBLIC shell32)

# Stage 1 proxy DLL: version.dll (forwards all 17 exports to System32\version.dll).
add_library(version SHARED
    src/dllmain.cpp
    src/version_proxy.cpp
    version_proxy.asm
    src/version.def
    src/hooks_observe.cpp
)
target_include_directories(version PRIVATE ${minhook_SOURCE_DIR}/include)
target_link_libraries(version PRIVATE qr_core minhook d3d11 dxgi)
set_target_properties(version PROPERTIES
    OUTPUT_NAME "version"
    SUFFIX ".dll"
)

# Offline verification test executable (runs without launching Dota).
add_executable(qr_resolver_test
    tests/resolver_test.cpp
)
target_link_libraries(qr_resolver_test PRIVATE qr_core)
