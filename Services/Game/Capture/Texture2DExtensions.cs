using OpenCvSharp;
using SharpDX.Direct3D11;

namespace TrustNTE.Services.Game.Capture
{
    /// <summary>
    /// Staging 纹理 → Mat 回读 —— 移植自 Fischless.GameCapture/Graphics/Helpers/Texture2DExtensions.cs。
    /// region 非 null 时按区域裁剪（去掉标题栏/边框），否则整纹理拷贝。
    /// </summary>
    public static class Texture2DExtensions
    {
        public static Mat? CreateMat(this Texture2D staging, Device d3dDevice, Texture2D surfaceTexture, ResourceRegion? region = null)
        {
            try
            {
                if (region != null)
                    d3dDevice.ImmediateContext.CopySubresourceRegion(surfaceTexture, 0, region, staging, 0);
                else
                    d3dDevice.ImmediateContext.CopyResource(surfaceTexture, staging);

                var dataBox = d3dDevice.ImmediateContext.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
                try
                {
                    using var mat = Mat.FromPixelData(staging.Description.Height, staging.Description.Width,
                        MatType.CV_8UC4, dataBox.DataPointer, (long)dataBox.RowPitch);
                    var dst = new Mat();
                    Cv2.CvtColor(mat, dst, ColorConversionCodes.BGRA2BGR);
                    return dst;
                }
                finally
                {
                    d3dDevice.ImmediateContext.UnmapSubresource(staging, 0);
                }
            }
            catch (Exception e)
            {
                System.Diagnostics.Debug.WriteLine($"[Capture] 纹理回读失败: {e.Message}");
                return null;
            }
        }
    }
}
