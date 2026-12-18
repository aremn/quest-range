using System.Runtime.InteropServices;

namespace QuestRange;

// Opens the textures that the DLL in the Dota copy shares, on StereoKit's D3D11 device, and takes
// the newest pair that the GPU has finished. Never waits for the game.
internal sealed unsafe class EyePairs(NativePoseBridge bridge, nint device) : IDisposable
{
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);

    readonly nint[] textures = new nint[NativeEyeExport.Slots];
    nint fence;
    uint generation;

    public int Width { get; private set; }
    public int Height { get; private set; }

    static nint Query(nint unknown, string iid)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, new Guid(iid), out var result));
        return result;
    }

    void Open(NativeEyeExport* eyes)
    {
        Close();
        uint opening = Volatile.Read(ref eyes->Generation);
        // ID3D11Device1::OpenSharedResource1 (48) and ID3D11Device5::OpenSharedFence (67), d3d11_1.h and d3d11_4.h.
        nint device1 = Query(device, "a04bfb29-08ef-43d6-a49c-a9bdbdcbe686");
        nint device5 = Query(device, "8ffde202-a0e7-45df-9e01-e837801b5ea0");
        try
        {
            var openTexture = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)(*(nint**)device1)[48];
            var openFence = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)(*(nint**)device5)[67];
            Guid textureId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), fenceId = new("affde9d1-1df7-4bb7-8a34-0f46251dab80");
            nint opened = 0;
            Marshal.ThrowExceptionForHR(openFence(device5, (nint)eyes->Fence, &fenceId, &opened));
            fence = opened;
            CloseHandle((nint)eyes->Fence);
            for (int i = 0; i < textures.Length; i++)
            {
                Marshal.ThrowExceptionForHR(openTexture(device1, (nint)eyes->Textures[i], &textureId, &opened));
                textures[i] = opened;
                CloseHandle((nint)eyes->Textures[i]);
            }
        }
        finally
        {
            Marshal.Release(device5);
            Marshal.Release(device1);
        }
        (Width, Height) = ((int)eyes->Width, (int)eyes->Height);
        generation = opening;
    }

    // The newest finished pair after the given frame. The texture stays untouched until the next call.
    public bool TryTake(ulong after, out nint texture, out ulong frameId)
    {
        (texture, frameId) = (0, 0);
        var eyes = bridge.Eyes;
        if (Volatile.Read(ref eyes->Generation) == 0 || eyes->ConsumerPid != Environment.ProcessId) return false;
        if (Volatile.Read(ref eyes->Generation) != generation) Open(eyes);
        // ID3D11Fence::GetCompletedValue (8), d3d11_3.h.
        ulong done = ((delegate* unmanaged[Stdcall]<nint, ulong>)(*(nint**)fence)[8])(fence);
        var pairs = &eyes->Pair0;
        for (int attempt = 0; attempt < NativeEyeExport.Slots; attempt++)
        {
            int best = -1;
            ulong bestFence = 0, bestFrame = 0;
            for (int i = 0; i < NativeEyeExport.Slots; i++)
            {
                ulong id = Volatile.Read(ref pairs[i].FrameId), value = Volatile.Read(ref pairs[i].FenceValue);
                if (id <= after || value > done || value <= bestFence) continue;
                (best, bestFence, bestFrame) = (i, value, id);
            }
            if (best < 0) return false;
            Volatile.Write(ref eyes->Reading, best);
            Thread.MemoryBarrier();
            // The game clears the id before it reuses a slot, then looks at Reading.
            if (Volatile.Read(ref pairs[best].FrameId) != bestFrame) continue;
            (texture, frameId) = (textures[best], bestFrame);
            return true;
        }
        return false;
    }

    void Close()
    {
        for (int i = 0; i < textures.Length; i++)
        {
            if (textures[i] != 0) Marshal.Release(textures[i]);
            textures[i] = 0;
        }
        if (fence != 0) Marshal.Release(fence);
        fence = 0;
    }

    public void Dispose() => Close();
}
