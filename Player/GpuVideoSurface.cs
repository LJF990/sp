using System.Windows;
using System.Windows.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;
using D9 = Vortice.Direct3D9;
using AV = FFmpeg.AutoGen;

namespace SecureVideo.Player;

// FFmpeg produces D3D11 texture slices. WPF's D3DImage consumes a D3D9Ex surface.
// The two devices share one render target on the same adapter, with no CPU readback.
internal sealed unsafe class GpuVideoSurface : IDisposable
{
    private readonly D9.IDirect3D9Ex d3d9 = null!;
    private readonly D9.IDirect3DDevice9Ex display = null!;
    private readonly D9.IDirect3DTexture9 texture = null!;
    private readonly D9.IDirect3DSurface9 backBuffer = null!;
    private readonly ID3D11Device device = null!;
    private readonly ID3D11DeviceContext context = null!;
    private readonly ID3D11VideoDevice video = null!;
    private readonly ID3D11VideoContext pipeline = null!;
    private readonly ID3D11VideoProcessorEnumerator formats = null!;
    private readonly ID3D11VideoProcessor processor = null!;
    private readonly ID3D11Texture2D target = null!;
    private readonly ID3D11VideoProcessorOutputView output = null!;
    private readonly Int32Rect bounds;
    private bool attached;
    public D3DImage Image { get; } = new();
    public string Adapter { get; }

    private static AV.AVD3D11VADeviceContext* Hardware(AV.AVFrame* frame)
    {
        var frames = (AV.AVHWFramesContext*)frame->hw_frames_ctx->data;
        return (AV.AVD3D11VADeviceContext*)frames->device_ctx->hwctx;
    }

    public bool Matches(VideoFrame image) => bounds.Width == image.Width && bounds.Height == image.Height &&
        device.NativePointer == (nint)Hardware(image.TextureFrame)->device;

    public GpuVideoSurface(nint window, VideoFrame first)
    {
        bounds = new Int32Rect(0, 0, first.Width, first.Height);
        uint width = (uint)first.Width, height = (uint)first.Height;
        try
        {
            var hw = Hardware(first.TextureFrame);
            // These pointers are borrowed from FFmpeg. Each wrapper owns an additional reference.
            device = new ID3D11Device((nint)hw->device);
            device.AddRef();
            context = new ID3D11DeviceContext((nint)hw->device_context);
            context.AddRef();
            video = device.QueryInterface<ID3D11VideoDevice>();
            pipeline = context.QueryInterface<ID3D11VideoContext>();
            using var dxgi = device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            var description = adapter.Description;
            Adapter = description.Description.TrimEnd('\0', ' ');
            d3d9 = D9.D3D9.Direct3DCreate9Ex();
            uint index = 0;
            for (; index < d3d9.AdapterCount; index++)
            {
                var id = d3d9.GetAdapterLuid(index);
                if (id.LowPart == description.Luid.LowPart && id.HighPart == description.Luid.HighPart) break;
            }
            if (index == d3d9.AdapterCount) throw new GpuPlaybackException("显示设备与解码显卡不匹配");
            display = d3d9.CreateDeviceEx(index, D9.DeviceType.Hardware, window,
                D9.CreateFlags.Multithreaded | D9.CreateFlags.FpuPreserve | D9.CreateFlags.HardwareVertexProcessing,
                new D9.PresentParameters { Windowed = true, SwapEffect = D9.SwapEffect.Discard,
                    DeviceWindowHandle = window, BackBufferWidth = 1, BackBufferHeight = 1 });
            nint shared = 0;
            texture = display.CreateTexture(width, height, 1, D9.Usage.RenderTarget, D9.Format.X8R8G8B8,
                D9.Pool.Default, ref shared);
            backBuffer = texture.GetSurfaceLevel(0);
            target = device.OpenSharedResource<ID3D11Texture2D>(shared);
            formats = video.CreateVideoProcessorEnumerator(new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = width, InputHeight = height, InputFrameRate = new Rational(30, 1),
                OutputWidth = width, OutputHeight = height, OutputFrameRate = new Rational(30, 1),
                Usage = VideoUsage.PlaybackNormal
            });
            processor = video.CreateVideoProcessor(formats, 0);
            output = video.CreateVideoProcessorOutputView(target, formats, new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D
            });
            var rect = new Vortice.RawRect(0, 0, first.Width, first.Height);
            pipeline.VideoProcessorSetStreamSourceRect(processor, 0, true, rect);
            pipeline.VideoProcessorSetStreamDestRect(processor, 0, true, rect);
            pipeline.VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
        }
        catch { Dispose(); throw; }
    }

    // Called synchronously by the dispatcher while the decoder is waiting, so the
    // immediate context and the input slice cannot be reused until submission finishes.
    public void Present(VideoFrame image)
    {
        var frame = image.TextureFrame;
        using var source = new ID3D11Texture2D((nint)frame->data[0]);
        source.AddRef();
        using var input = video.CreateVideoProcessorInputView(source, formats, new VideoProcessorInputViewDescription
        {
            ViewDimension = VideoProcessorInputViewDimension.Texture2D,
            Texture2D = new Texture2DVideoProcessorInputView { ArraySlice = (uint)(nuint)frame->data[1] }
        });
        pipeline.VideoProcessorSetStreamColorSpace(processor, 0, new VideoProcessorColorSpace
        {
            // Match swscale's default BT.601 matrix for untagged sources.
            YCbCr_Matrix = frame->colorspace == AV.AVColorSpace.AVCOL_SPC_BT709 ? 1u : 0u,
            Nominal_Range = frame->color_range == AV.AVColorRange.AVCOL_RANGE_JPEG ? 2u : 1u
        });
        Image.Lock();
        try
        {
            Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBuffer.NativePointer);
            attached = true;
            if (!Image.IsFrontBufferAvailable) throw new GpuPlaybackException("显卡显示缓冲区不可用");
            pipeline.VideoProcessorBlt(processor, output, 0,
                [new VideoProcessorStream { Enable = true, InputSurface = input }]).CheckError();
            context.Flush();
            device.DeviceRemovedReason.CheckError();
            Image.AddDirtyRect(bounds);
        }
        finally { Image.Unlock(); }
    }

    public void Dispose()
    {
        try
        {
            if (attached)
            {
                Image.Lock();
                try { Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0); attached = false; }
                finally { Image.Unlock(); }
            }
        }
        finally
        {
            output?.Dispose();
            processor?.Dispose();
            formats?.Dispose();
            target?.Dispose();
            backBuffer?.Dispose();
            texture?.Dispose();
            display?.Dispose();
            d3d9?.Dispose();
            pipeline?.Dispose();
            video?.Dispose();
            context?.Dispose();
            device?.Dispose();
        }
    }
}
