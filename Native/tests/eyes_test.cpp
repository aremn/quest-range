// Stands in for Dota: draws a coded color per eye for every headset pose and shares the pairs the way the DLL does.
// Run by `Checks --eyes`. Red and green carry the frame id, blue tells the eyes apart.
#include "eye_exporter.hpp"
#include "pose_consumer.hpp"

#include <windows.h>
#include <d3d11_4.h>
#include <cstdio>
#include <cstdlib>

namespace {

ID3D11Texture2D* MakeTarget(ID3D11Device* device, UINT width, UINT height, ID3D11RenderTargetView** view) {
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = width;
    desc.Height = height;
    desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_TYPELESS; // Dota's back buffer is typeless too.
    desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    ID3D11Texture2D* texture = nullptr;
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &texture))) std::exit(2);
    D3D11_RENDER_TARGET_VIEW_DESC rtv{};
    rtv.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    rtv.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
    if (FAILED(device->CreateRenderTargetView(texture, &rtv, view))) std::exit(2);
    return texture;
}

} // namespace

int main(int argc, char** argv) {
    const double seconds = argc > 1 ? std::atof(argv[1]) : 5;
    ID3D11Device* device = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION,
            &device, nullptr, &ctx))) return 2;
    ID3D11RenderTargetView *view = nullptr, *unused = nullptr;
    ID3D11Texture2D* eye = MakeTarget(device, 640, 480, &view);
    ID3D11Texture2D* loads[2] = {MakeTarget(device, 4096, 4096, &unused), MakeTarget(device, 4096, 4096, &unused)};

    LARGE_INTEGER freq{}, start{}, now{};
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&start);
    qr::PoseRingConsumer poses;
    qr::EyeExporter exporter;
    uint64_t last = 0, frames = 0, repeats = 0;
    while (true) {
        QueryPerformanceCounter(&now);
        if (static_cast<double>(now.QuadPart - start.QuadPart) / freq.QuadPart > seconds) break;
        qr::PoseRingSlot pose{};
        if (!poses.WaitForPose(pose, last, 20, freq.QuadPart)) {
            poses.WriteTelemetry(0, 0, 0, 0, 1, qr::kModeObserve);
            Sleep(5);
            continue;
        }
        if (pose.frameId == last) ++repeats;
        last = pose.frameId;
        // Keep the GPU busy, so a reader that ignores the fence sees an old color.
        for (int i = 0; i < 40; ++i) ctx->CopyResource(loads[i & 1], loads[~i & 1]);
        for (int i = 0; i < 2; ++i) {
            const float color[4] = {(last & 255) / 255.f, ((last >> 8) & 255) / 255.f, i ? 1.f : 0.f, 1};
            ctx->ClearRenderTargetView(view, color);
            exporter.CopyEye(ctx, eye, i, poses.Ring());
        }
        exporter.Publish(ctx, last, poses.Ring());
        poses.WriteTelemetry(last, 0, 0, 0, static_cast<uint32_t>(++frames), qr::kModeStereo);
    }
    std::printf("pairs=%llu repeats=%llu last=%llu\n", exporter.Published(), repeats, last);
    return exporter.Published() > 0 ? 0 : 1;
}
