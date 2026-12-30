namespace Sia.WebGPU;

public static unsafe partial class Wgpu
{
    public static void ClearBuffer(
        WgpuHandle<WGPUCommandEncoder> commandEncoder,
        WgpuHandle<WGPUBuffer> buffer,
        ulong offset,
        ulong size) =>
        WgpuUnsafe.wgpuCommandEncoderClearBuffer(GetPointer(commandEncoder), GetPointer(buffer), offset, size);

    public static void CopyBuffer(
        WgpuHandle<WGPUCommandEncoder> commands,
        WgpuHandle<WGPUBuffer> source,
        WgpuHandle<WGPUBuffer> destination,
        ulong byteCount,
        ulong sourceByteOffset = 0,
        ulong destinationByteOffset = 0)
        => CopyBufferToBuffer(commands, source, sourceByteOffset, destination, destinationByteOffset, byteCount);

    public static void CopyBufferToBuffer(
        WgpuHandle<WGPUCommandEncoder> commandEncoder,
        WgpuHandle<WGPUBuffer> source,
        ulong sourceOffset,
        WgpuHandle<WGPUBuffer> destination,
        ulong destinationOffset,
        ulong size) =>
        WgpuUnsafe.wgpuCommandEncoderCopyBufferToBuffer(
            GetPointer(commandEncoder),
            GetPointer(source),
            sourceOffset,
            GetPointer(destination),
            destinationOffset,
            size);

    public static void CopyBufferToTexture(
        WgpuHandle<WGPUCommandEncoder> encoder,
        in WGPUTexelCopyBufferInfo source,
        in WGPUTexelCopyTextureInfo destination,
        in WGPUExtent3D size)
    {
#if BROWSER
        if (size.Width > 0 && size.Height > 0 && size.DepthOrArrayLayers > 1
            && source.Layout.RowsPerImage > size.Height && source.Layout.RowsPerImage != uint.MaxValue
            && source.Layout.BytesPerRow > 0 && source.Layout.BytesPerRow != uint.MaxValue
            && source.Buffer != null && destination.Texture != null && destination.MipLevel < 32
            && WgpuUnsafe.wgpuTextureGetDimension(destination.Texture) == WGPUTextureDimension._3D) {
            var depth = WgpuUnsafe.wgpuTextureGetDepthOrArrayLayers(destination.Texture) >> (int)destination.MipLevel;
            if (destination.Origin.Z <= depth && size.DepthOrArrayLayers <= depth - destination.Origin.Z) {
                CopySlices(GetPointer(encoder), source, destination, size);
                return;
            }
        }

        static void CopySlices(WGPUCommandEncoder* encoder, WGPUTexelCopyBufferInfo source,
            WGPUTexelCopyTextureInfo destination, WGPUExtent3D size)
        {
            var depth = size.DepthOrArrayLayers;
            var offset = source.Layout.Offset;
            var origin = destination.Origin.Z;
            var stride = (ulong)source.Layout.BytesPerRow * source.Layout.RowsPerImage;
            _ = checked(offset + stride * (depth - 1));
            _ = checked(origin + (depth - 1));
            size.DepthOrArrayLayers = 1;
            for (uint slice = 0; slice < depth; slice++) {
                source.Layout.Offset = offset + stride * slice;
                destination.Origin.Z = origin + slice;
                WgpuUnsafe.wgpuCommandEncoderCopyBufferToTexture(encoder, &source, &destination, &size);
            }
        }
#endif
        fixed (WGPUTexelCopyBufferInfo* sourcePointer = &source)
        fixed (WGPUTexelCopyTextureInfo* destinationPointer = &destination)
        fixed (WGPUExtent3D* sizePointer = &size) {
            WgpuUnsafe.wgpuCommandEncoderCopyBufferToTexture(
                GetPointer(encoder), sourcePointer, destinationPointer, sizePointer);
        }
    }

    public static void CopyTextureToBuffer(
        WgpuHandle<WGPUCommandEncoder> encoder,
        in WGPUTexelCopyTextureInfo source,
        in WGPUTexelCopyBufferInfo destination,
        in WGPUExtent3D size)
    {
        fixed (WGPUTexelCopyTextureInfo* sourcePointer = &source)
        fixed (WGPUTexelCopyBufferInfo* destinationPointer = &destination)
        fixed (WGPUExtent3D* sizePointer = &size) {
            WgpuUnsafe.wgpuCommandEncoderCopyTextureToBuffer(
                GetPointer(encoder), sourcePointer, destinationPointer, sizePointer);
        }
    }

    public static void CopyTextureToTexture(
        WgpuHandle<WGPUCommandEncoder> encoder,
        in WGPUTexelCopyTextureInfo source,
        in WGPUTexelCopyTextureInfo destination,
        in WGPUExtent3D size)
    {
        fixed (WGPUTexelCopyTextureInfo* sourcePointer = &source)
        fixed (WGPUTexelCopyTextureInfo* destinationPointer = &destination)
        fixed (WGPUExtent3D* sizePointer = &size) {
            WgpuUnsafe.wgpuCommandEncoderCopyTextureToTexture(
                GetPointer(encoder), sourcePointer, destinationPointer, sizePointer);
        }
    }

    public static void CopyTextureToBuffer(
        WgpuHandle<WGPUCommandEncoder> encoder,
        in WGPUTexelCopyTextureInfo source,
        in WGPUTexelCopyBufferInfo destination,
        in WGPUExtent3D size,
        in WGPUTexelCopyTextureInfo intermediate)
    {
        CopyTextureToTexture(encoder, in source, in intermediate, in size);
        CopyTextureToBuffer(encoder, in intermediate, in destination, in size);
    }

    public static void CopyTextureToBuffer(
        WgpuHandle<WGPUCommandEncoder> commandEncoder,
        WgpuHandle<WGPUTexture> source,
        WgpuHandle<WGPUBuffer> destination,
        uint width,
        uint height,
        uint bytesPerRow,
        uint mipLevel = 0)
    {
        var sourceInfo = new WGPUTexelCopyTextureInfo {
            Texture = GetPointer(source),
            MipLevel = mipLevel,
            Origin = default,
            Aspect = WGPUTextureAspect.All
        };
        var destinationInfo = new WGPUTexelCopyBufferInfo {
            Layout = new WGPUTexelCopyBufferLayout {
                Offset = 0,
                BytesPerRow = bytesPerRow,
                RowsPerImage = height
            },
            Buffer = GetPointer(destination)
        };
        var extent = new WGPUExtent3D { Width = width, Height = height, DepthOrArrayLayers = 1 };
        WgpuUnsafe.wgpuCommandEncoderCopyTextureToBuffer(
            GetPointer(commandEncoder), &sourceInfo, &destinationInfo, &extent);
    }
}
