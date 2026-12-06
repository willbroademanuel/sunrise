using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Sunrise.Rendering;

/// <summary>
/// Converts BGRA frames to NV12 (BT.709, limited range) on the GPU with the D3D11 video processor.
/// This removes the CPU colour conversion that otherwise limits FFmpeg to ~70 fps on laptop CPUs, and
/// cuts the data piped to the encoder from 8 MB to 3 MB per 1080p frame. Not thread-safe.
/// </summary>
internal sealed unsafe class GpuNv12Converter : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    public int FrameBytes => Width * Height * 3 / 2;
    /// <summary>BGRA texture the caller fills (CopyResource from a capture texture, or Upload from memory).</summary>
    public ID3D11Texture2D InputTexture => _input;

    readonly bool _ownsDevice;
    readonly ID3D11Device _dev;
    readonly ID3D11DeviceContext _ctx;
    readonly ID3D11VideoDevice _vdev;
    readonly ID3D11VideoContext _vctx;
    readonly ID3D11VideoProcessorEnumerator _enum;
    readonly ID3D11VideoProcessor _vp;
    readonly ID3D11Texture2D _input, _output;
    // Two readback textures: if the newest conversion is still on the GPU we read the previous one instead of stalling.
    readonly ID3D11Texture2D[] _staging = new ID3D11Texture2D[2];
    int _latest = -1;
    int _submitted;     // conversions so far, capped at 2 (a "previous" readback only exists from the second one)
    readonly ID3D11VideoProcessorInputView _inView;
    readonly ID3D11VideoProcessorOutputView _outView;

    /// <summary>Creates its own D3D11 device (for export).</summary>
    public static GpuNv12Converter CreateStandalone(int width, int height)
    {
        D3D11.D3D11CreateDevice((IDXGIAdapter?)null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out ID3D11Device dev, out ID3D11DeviceContext ctx).CheckError();
        return new GpuNv12Converter(dev, ctx, width, height, width, height, ownsDevice: true);
    }

    /// <param name="inputWidth">Size of the BGRA input texture (may be 1px larger than the even output size).</param>
    public GpuNv12Converter(ID3D11Device dev, ID3D11DeviceContext ctx, int inputWidth, int inputHeight, int width, int height, bool ownsDevice = false)
    {
        _dev = dev; _ctx = ctx; _ownsDevice = ownsDevice;
        Width = width; Height = height;
        _vdev = dev.QueryInterface<ID3D11VideoDevice>();
        _vctx = ctx.QueryInterface<ID3D11VideoContext>();

        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputWidth = (uint)inputWidth, InputHeight = (uint)inputHeight,
            OutputWidth = (uint)width, OutputHeight = (uint)height,
            InputFrameRate = new Rational(60, 1), OutputFrameRate = new Rational(60, 1),
            Usage = VideoUsage.OptimalQuality,
        };
        _vdev.CreateVideoProcessorEnumerator(content, out _enum).CheckError();
        _vdev.CreateVideoProcessor(_enum, 0, out _vp).CheckError();

        _input = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)inputWidth, (uint)inputHeight, 1, 1,
            BindFlags.RenderTarget | BindFlags.ShaderResource));
        _output = dev.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)width, (uint)height, 1, 1, BindFlags.RenderTarget));
        for (int i = 0; i < 2; i++)
            _staging[i] = dev.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)width, (uint)height, 1, 1, BindFlags.None,
                ResourceUsage.Staging, CpuAccessFlags.Read));

        _vdev.CreateVideoProcessorInputView(_input, _enum, new VideoProcessorInputViewDescription
        {
            ViewDimension = VideoProcessorInputViewDimension.Texture2D,
        }, out _inView).CheckError();
        _vdev.CreateVideoProcessorOutputView(_output, _enum, new VideoProcessorOutputViewDescription
        {
            ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
        }, out _outView).CheckError();

        // Exact colour handling: full-range sRGB in, BT.709 limited-range YUV out, no driver "enhancements".
        using (var vctx1 = _vctx.QueryInterfaceOrNull<ID3D11VideoContext1>())
        {
            if (vctx1 != null)
            {
                vctx1.VideoProcessorSetStreamColorSpace1(_vp, 0, ColorSpaceType.RgbFullG22NoneP709);
                vctx1.VideoProcessorSetOutputColorSpace1(_vp, ColorSpaceType.YcbcrStudioG22LeftP709);
            }
        }
        _vctx.VideoProcessorSetStreamFrameFormat(_vp, 0, VideoFrameFormat.Progressive);
        _vctx.VideoProcessorSetStreamAutoProcessingMode(_vp, 0, false);
        var rect = new Vortice.RawRect(0, 0, width, height);
        _vctx.VideoProcessorSetStreamSourceRect(_vp, 0, true, rect);
        _vctx.VideoProcessorSetStreamDestRect(_vp, 0, true, rect);
        _vctx.VideoProcessorSetOutputTargetRect(_vp, true, rect);
    }

    /// <summary>Copies a BGRA frame from memory into the input texture.</summary>
    public void Upload(byte* bgra, int stride)
    {
        _ctx.UpdateSubresource(_input, 0, null, (IntPtr)bgra, (uint)stride, 0);
    }

    /// <summary>Converts the current input texture into the readback buffer. Returns immediately (GPU works asynchronously).</summary>
    public void Submit()
    {
        var stream = new VideoProcessorStream { Enable = true, InputSurface = _inView };
        _vctx.VideoProcessorBlt(_vp, _outView, 0, 1, new[] { stream }).CheckError();
        int k = (_latest + 1) & 1;
        _ctx.CopyResource(_staging[k], _output);
        _ctx.Flush();
        _latest = k;
        if (_submitted < 2) _submitted++;
    }

    /// <summary>Submit + Read (always waits for this exact frame).</summary>
    public void Convert(byte[] dst)
    {
        Submit();
        Read(dst, allowPrevious: false);
    }

    /// <summary>Copies the most recently submitted frame as tightly packed NV12 (Y plane then UV plane) into dst.</summary>
    /// <param name="allowPrevious">If the newest conversion is not finished yet, use the one before it instead of waiting.</param>
    /// <returns>False if the older frame was used, so the newest one still has to be read.</returns>
    public bool Read(byte[] dst, bool allowPrevious = true)
    {
        bool newest = true;
        int k = Math.Max(0, _latest);
        var tex = _staging[k];
        MappedSubresource m;
        var r = _ctx.Map(tex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out m);
        if (r.Failure)
        {
            // Never fall back to a buffer nothing was written to: all-zero NV12 shows as solid green.
            if (allowPrevious && _submitted >= 2 && r.Code == Vortice.DXGI.ResultCode.WasStillDrawing.Code)
            {
                tex = _staging[k ^ 1];
                newest = false;
            }
            m = _ctx.Map(tex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        }
        try
        {
            int pitch = (int)m.RowPitch;
            byte* src = (byte*)m.DataPointer;
            fixed (byte* d = dst)
            {
                if (pitch == Width)
                {
                    Buffer.MemoryCopy(src, d, dst.Length, (long)Width * Height * 3 / 2);
                }
                else
                {
                    for (int y = 0; y < Height; y++)
                        Buffer.MemoryCopy(src + (long)y * pitch, d + (long)y * Width, Width, Width);
                    byte* uvSrc = src + (long)pitch * Height;
                    byte* uvDst = d + (long)Width * Height;
                    for (int y = 0; y < Height / 2; y++)
                        Buffer.MemoryCopy(uvSrc + (long)y * pitch, uvDst + (long)y * Width, Width, Width);
                }
            }
        }
        finally { _ctx.Unmap(tex, 0); }
        return newest;
    }

    public void Dispose()
    {
        _inView.Dispose(); _outView.Dispose();
        _staging[0].Dispose(); _staging[1].Dispose(); _output.Dispose(); _input.Dispose();
        _vp.Dispose(); _enum.Dispose();
        _vctx.Dispose(); _vdev.Dispose();
        if (_ownsDevice) { _ctx.Dispose(); _dev.Dispose(); }
    }
}
