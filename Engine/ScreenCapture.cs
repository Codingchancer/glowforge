using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GlowForge.Engine;

// Grabs the primary monitor through DXGI Desktop Duplication and shrinks it on the GPU (mip chain), so only a
// ~100×60 image crosses to the CPU. Covers borderless and most full-screen games, which GDI often shows black.
// Gives null when it can't run (remote desktop, a secure desktop such as UAC, a mode change); the caller then
// uses GDI for a while and tries again.
sealed class DuplicationCapture : IDisposable
{
    ID3D11Device dev;
    ID3D11DeviceContext ctx;
    IDXGIOutputDuplication dup;
    ID3D11Texture2D mipTex, staging;
    ID3D11ShaderResourceView srv;
    int level, lw, lh;
    bool haveFrame;

    public static DuplicationCapture TryCreate(int monitor)
    {
        var c = new DuplicationCapture();
        try { if (c.Open(monitor)) return c; } catch { }
        c.Dispose();
        return null;
    }

    // Monitors in the order the Screen Ambience setting counts them: the main one (at 0,0) first, then left to right.
    public static List<Rectangle> Monitors() => Screen.AllScreens.Select(s => s.Bounds)
        .OrderBy(b => b.X == 0 && b.Y == 0 ? 0 : 1).ThenBy(b => b.X).ThenBy(b => b.Y).ToList();

    bool Open(int monitor)
    {
        var list = Monitors();
        var want = list[Math.Clamp(monitor, 0, list.Count - 1)];
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                {
                    using (output)
                    {
                        var d = output.Description;
                        if (!d.AttachedToDesktop || d.DesktopCoordinates.Left != want.X || d.DesktopCoordinates.Top != want.Y) continue;
                        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, null, out dev, out ctx).CheckError();
                        using var o1 = output.QueryInterface<IDXGIOutput1>();
                        dup = o1.DuplicateOutput(dev);
                        var desc = dup.Description.ModeDescription;
                        Setup((int)desc.Width, (int)desc.Height);
                        return true;
                    }
                }
        }
        return false;
    }

    void Setup(int w, int h)
    {
        // smallest mip that is still at least 96 px wide; everything below is averaged by the GPU
        int levels = 1;
        while ((w >> levels) >= 96 && levels < 12) levels++;
        level = levels - 1;
        lw = Math.Max(1, w >> level);
        lh = Math.Max(1, h >> level);
        mipTex = dev.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w, Height = (uint)h, MipLevels = (uint)levels, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource, MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        srv = dev.CreateShaderResourceView(mipTex);
        staging = dev.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)lw, Height = (uint)lh, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
    }

    // Fills dst (dw×dh). Returns false when the capture is lost and should be recreated.
    public unsafe bool Grab(Rgba[] dst, int dw, int dh)
    {
        var r = dup.AcquireNextFrame(30, out var info, out var res);
        if (r == Vortice.DXGI.ResultCode.WaitTimeout) return haveFrame;   // nothing changed on screen: keep the last image
        if (r.Failure) return false;
        try
        {
            if (info.LastPresentTime != 0 || !haveFrame)
            {
                using var tex = res.QueryInterface<ID3D11Texture2D>();
                ctx.CopySubresourceRegion(mipTex, 0, 0, 0, 0, tex, 0);
                ctx.GenerateMips(srv);
                ctx.CopySubresourceRegion(staging, 0, 0, 0, 0, mipTex, (uint)level);
                var map = ctx.Map(staging, 0, MapMode.Read);
                try
                {
                    byte* p = (byte*)map.DataPointer;
                    // box-average the small mip down to the canvas size
                    for (int y = 0; y < dh; y++)
                    {
                        int y0 = y * lh / dh, y1 = Math.Max(y0 + 1, (y + 1) * lh / dh);
                        for (int x = 0; x < dw; x++)
                        {
                            int x0 = x * lw / dw, x1 = Math.Max(x0 + 1, (x + 1) * lw / dw);
                            float rr = 0, gg = 0, bb = 0; int n = 0;
                            for (int yy = y0; yy < y1; yy++)
                            {
                                byte* row = p + yy * map.RowPitch;
                                for (int xx = x0; xx < x1; xx++, n++) { bb += row[xx * 4]; gg += row[xx * 4 + 1]; rr += row[xx * 4 + 2]; }
                            }
                            dst[y * dw + x] = new Rgba(rr / n / 255f, gg / n / 255f, bb / n / 255f);
                        }
                    }
                }
                finally { ctx.Unmap(staging, 0); }
                haveFrame = true;
            }
        }
        finally
        {
            res?.Dispose();
            dup.ReleaseFrame();
        }
        return true;
    }

    public void Dispose()
    {
        staging?.Dispose(); srv?.Dispose(); mipTex?.Dispose();
        dup?.Dispose(); ctx?.Dispose(); dev?.Dispose();
    }
}
