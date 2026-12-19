// Stands in for Dota: draws a coded color per eye for every headset pose and shares the pairs the way the DLL does.
// Run by `Checks --eyes`. Red and green carry the frame id, blue tells the eyes apart, alpha carries the depth sky mask.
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

// Matches Dota's DSV format (DXGI_FORMAT_R24G8_TYPELESS): top strip cleared to sky (1.0), rest solid geometry (0.5).
ID3D11Texture2D* MakeDepth(ID3D11Device* device, ID3D11DeviceContext* ctx, UINT width, UINT height) {
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = width;
    desc.Height = height;
    desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_R24G8_TYPELESS;
    desc.BindFlags = D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE;
    ID3D11Texture2D* depth = nullptr;
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &depth))) std::exit(2);

    D3D11_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
    dsvDesc.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
    dsvDesc.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
    ID3D11DepthStencilView* dsv = nullptr;
    if (FAILED(device->CreateDepthStencilView(depth, &dsvDesc, &dsv))) std::exit(2);
    ctx->ClearDepthStencilView(dsv, D3D11_CLEAR_DEPTH, 0.5f, 0);

    // Copy a 64-row sky strip (clear depth 1.0) into the top of the depth buffer.
    D3D11_TEXTURE2D_DESC skyDesc = desc;
    skyDesc.Height = 64;
    ID3D11Texture2D* skyTex = nullptr;
    ID3D11DepthStencilView* skyDsv = nullptr;
    if (FAILED(device->CreateTexture2D(&skyDesc, nullptr, &skyTex))) std::exit(2);
    if (FAILED(device->CreateDepthStencilView(skyTex, &dsvDesc, &skyDsv))) std::exit(2);
    ctx->ClearDepthStencilView(skyDsv, D3D11_CLEAR_DEPTH, 1.0f, 0);
    ctx->CopySubresourceRegion(depth, 0, 0, 0, 0, skyTex, 0, nullptr);
    skyDsv->Release();
    skyTex->Release();
    dsv->Release();
    return depth;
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
    ID3D11RenderTargetView* skyColorView = nullptr;
    ID3D11Texture2D* skyColor = MakeTarget(device, 640, 64, &skyColorView);
    const float black[4] = {0.f, 0.f, 0.f, 1.f};
    ctx->ClearRenderTargetView(skyColorView, black);
    ID3D11Texture2D* depth = MakeDepth(device, ctx, 640, 480);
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
            // Simulate Dota's black sky void in the top 64 rows so border color dilation is exercised on GPU.
            ctx->CopySubresourceRegion(eye, 0, 0, 0, 0, skyColor, 0, nullptr);
            exporter.CopyEye(ctx, eye, depth, i, poses.Ring());
        }
        exporter.Publish(ctx, last, poses.Ring());
        poses.WriteTelemetry(last, 0, 0, 0, static_cast<uint32_t>(++frames), qr::kModeStereo);
    }
    skyColorView->Release();
    skyColor->Release();
    depth->Release();
    std::printf("pairs=%llu repeats=%llu last=%llu\n", exporter.Published(), repeats, last);
    return exporter.Published() > 0 ? 0 : 1;
}
