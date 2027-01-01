#nullable enable
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Nullscent.Skin
{
    public enum SkinAssetOrigin { Skin, Internal, IntentionalBlank }

    public sealed class ResolvedSkinAsset
    {
        public Texture2D? Texture { get; init; }
        public string? ResolvedPath { get; init; }
        public Vector2 LogicalSize { get; init; }
        public Vector2 SourcePixelSize { get; init; }
        public Vector2 TexturePixelSize { get; init; }
        public SkinAssetOrigin Origin { get; init; }
        public bool IsHighResolution { get; init; }
    }

    // Owns only textures loaded from one selected skin. Null means that the existing
    // geometric/text fallback in the renderer is the internal Nullscent asset.
    public sealed class SkinAssetResolver : IDisposable
    {
        public const long DefaultMaxVramBytes = 256L * 1024 * 1024; // 256 MiB per active skin

        private readonly GraphicsDevice graphics;
        private readonly string? root;
        private readonly Dictionary<string, ResolvedSkinAsset> cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DecodedSkinPayload> predecoded = new(StringComparer.OrdinalIgnoreCase);
        private readonly Texture2D blank;
        private readonly bool preferHd;
        private readonly long maxVramBytes;
        private readonly int maxTextureLimit;
        public long UploadedVramBytes { get; private set; }
        public long MaxVramBytes => maxVramBytes;
        public List<string> Warnings { get; } = new();

        internal sealed record DecodedSkinPayload(
            byte[] Pixels,
            int UploadWidth,
            int UploadHeight,
            Vector2 LogicalSize,
            Vector2 SourcePixelSize,
            string ResolvedPath,
            bool IsHighResolution);

        public SkinAssetResolver(GraphicsDevice graphics, string? directory, bool preferHd, long maxVramBytes = DefaultMaxVramBytes)
        {
            this.graphics = graphics;
            root = directory == null ? null : Path.GetFullPath(directory);
            this.preferHd = preferHd;
            this.maxVramBytes = maxVramBytes > 0 ? maxVramBytes : DefaultMaxVramBytes;
            maxTextureLimit = graphics.GraphicsProfile == GraphicsProfile.Reach ? 2048 : 16384;
            blank = new Texture2D(graphics, 1, 1);
            blank.SetData(new[] { Color.Transparent });
        }

        /// <summary>
        /// Decodes and resizes the specified skin asset names in parallel on worker threads (pure CPU work).
        /// Subsequent Resolve() calls on the main thread consume the decoded RGBA buffer directly for fast GPU upload.
        /// </summary>
        public bool HasAnyCandidateFile(string name)
        {
            if (root == null || string.IsNullOrWhiteSpace(name)) return false;
            foreach (var candidate in CandidatePaths(name))
            {
                if (File.Exists(candidate.Path)) return true;
            }
            return false;
        }

        public void PredecodeParallel(IEnumerable<string> assetNames, int maxDimensionOverride = 0, bool preferStandardOverHd = false)
        {
            if (root == null) return;
            int effectiveLimit = maxDimensionOverride > 0
                ? Math.Min(maxTextureLimit, maxDimensionOverride)
                : maxTextureLimit;

            var uniqueNames = assetNames
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.Equals("_blank", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => !cache.ContainsKey(n) && !predecoded.ContainsKey(n))
                .ToArray();

            if (uniqueNames.Length == 0) return;

            Parallel.ForEach(uniqueNames, name =>
            {
                var payload = TryDecodeCpuPayload(name, effectiveLimit, preferStandardOverHd);
                if (payload != null)
                    predecoded.TryAdd(name, payload);
            });
        }

        internal DecodedSkinPayload? TryDecodeCpuPayload(string name, int dimensionLimit, bool preferStandardOverHd = false)
        {
            if (root == null) return null;
            IEnumerable<(string Path, bool Hd)> candidates = CandidatePaths(name);
            if (preferStandardOverHd)
                candidates = candidates.OrderBy(c => c.Hd ? 1 : 0);

            foreach (var candidate in candidates)
            {
                try
                {
                    if (!File.Exists(candidate.Path)) continue;
                    using var stream = File.OpenRead(candidate.Path);
                    Vector2? pairedStandardSize = null;
                    if (candidate.Hd && TryGetStandardLogicalSize(name, out Vector2 standardSize))
                    {
                        var highResolutionInfo = StbImageSharp.ImageInfo.FromStream(stream);
                        if (highResolutionInfo is { Width: > 0, Height: > 0 } dimensions)
                        {
                            var highResolutionSize = new Vector2(dimensions.Width, dimensions.Height);
                            if (HasExpectedHighResolutionDimensions(standardSize, highResolutionSize))
                                pairedStandardSize = standardSize;
                        }
                        stream.Position = 0;
                    }

                    if (!TryDecodeImageRgba(stream, out byte[] rgba, out int srcWidth, out int srcHeight))
                        continue;

                    (int uploadWidth, int uploadHeight) = ComputeUploadDimensions(srcWidth, srcHeight, dimensionLimit);
                    byte[] pixels = uploadWidth == srcWidth && uploadHeight == srcHeight
                        ? rgba
                        : ResizeBilinear(rgba, srcWidth, srcHeight, uploadWidth, uploadHeight);

                    return new DecodedSkinPayload(
                        pixels,
                        uploadWidth,
                        uploadHeight,
                        ResolveLogicalSize(new Vector2(srcWidth, srcHeight), candidate.Hd, pairedStandardSize),
                        new Vector2(srcWidth, srcHeight),
                        candidate.Path,
                        candidate.Hd);
                }
                catch
                {
                    // Fall through to normal Resolve error/warning path on main thread if needed.
                }
            }
            return null;
        }

        internal static bool CanAllocateWithinBudget(long currentBytes, int uploadWidth, int uploadHeight, long budgetBytes, out long textureBytes)
        {
            textureBytes = (long)Math.Max(0, uploadWidth) * Math.Max(0, uploadHeight) * 4L;
            return textureBytes > 0 && currentBytes + textureBytes <= budgetBytes;
        }

        public ResolvedSkinAsset Resolve(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return new ResolvedSkinAsset { Origin = SkinAssetOrigin.Internal };
            if (name.Equals("_blank", StringComparison.OrdinalIgnoreCase))
                return new ResolvedSkinAsset
                {
                    Texture = blank, LogicalSize = Vector2.One,
                    ResolvedPath = "_blank",
                    SourcePixelSize = Vector2.One, TexturePixelSize = Vector2.One,
                    Origin = SkinAssetOrigin.IntentionalBlank
                };
            if (cache.TryGetValue(name, out var cached)) return cached;

            var result = new ResolvedSkinAsset { Origin = SkinAssetOrigin.Internal };

            // Fast path: consume parallel pre-decoded RGBA buffer directly on main thread (GPU upload only).
            if (predecoded.TryRemove(name, out var payload))
            {
                if (CanAllocateWithinBudget(UploadedVramBytes, payload.UploadWidth, payload.UploadHeight, maxVramBytes, out long preBytes))
                {
                    Texture2D? texture = null;
                    try
                    {
                        texture = new Texture2D(graphics, payload.UploadWidth, payload.UploadHeight, false, SurfaceFormat.Color);
                        texture.SetData(payload.Pixels);
                        UploadedVramBytes += preBytes;
                        result = new ResolvedSkinAsset
                        {
                            Texture = texture,
                            ResolvedPath = payload.ResolvedPath,
                            LogicalSize = payload.LogicalSize,
                            SourcePixelSize = payload.SourcePixelSize,
                            TexturePixelSize = new Vector2(payload.UploadWidth, payload.UploadHeight),
                            Origin = SkinAssetOrigin.Skin,
                            IsHighResolution = payload.IsHighResolution
                        };
                        cache[name] = result;
                        return result;
                    }
                    catch
                    {
                        texture?.Dispose();
                    }
                }
                else
                {
                    Warnings.Add($"Skin VRAM budget ({maxVramBytes / (1024 * 1024)} MiB) exceeded while loading {name} ({payload.UploadWidth}x{payload.UploadHeight}); texture skipped.");
                    cache[name] = result;
                    return result;
                }
            }

            if (root != null)
            {
                foreach (var candidate in CandidatePaths(name))
                {
                    try
                    {
                        if (!File.Exists(candidate.Path)) continue;
                        using var stream = File.OpenRead(candidate.Path);
                        Vector2? pairedStandardSize = null;
                        if (candidate.Hd && TryGetStandardLogicalSize(name, out Vector2 standardSize))
                        {
                            var highResolutionInfo = StbImageSharp.ImageInfo.FromStream(stream);
                            if (highResolutionInfo is { Width: > 0, Height: > 0 } dimensions)
                            {
                                var highResolutionSize = new Vector2(dimensions.Width, dimensions.Height);
                                if (HasExpectedHighResolutionDimensions(standardSize, highResolutionSize))
                                    pairedStandardSize = standardSize;
                            }

                            stream.Position = 0;
                        }
                        if (!TryDecodeImageRgba(stream, out byte[] rgba, out int srcWidth, out int srcHeight))
                            throw new InvalidDataException("No se pudo decodificar la imagen.");
                        // Limitar cada eje de forma independiente (como MaxDimensionLimitedTextureLoaderStore de osu!lazer)
                        // para no destruir la nitidez horizontal de texturas LN ultra-altas (p. ej. 128x40000 -> 128x8192).
                        // LogicalSize conserva siempre las dimensiones originales.
                        int safeTextureLimit = graphics.GraphicsProfile == GraphicsProfile.Reach ? 2048 : 16384;
                        for (int limit = safeTextureLimit; limit >= 1024; limit /= 2)
                        {
                            (int uploadWidth, int uploadHeight) = ComputeUploadDimensions(srcWidth, srcHeight, limit);
                            if (!CanAllocateWithinBudget(UploadedVramBytes, uploadWidth, uploadHeight, maxVramBytes, out long estimatedBytes))
                            {
                                Warnings.Add($"Skin VRAM budget ({maxVramBytes / (1024 * 1024)} MiB) exceeded while loading {name} ({uploadWidth}x{uploadHeight}); texture skipped.");
                                Console.WriteLine($"[SkinAssetResolver] {name}: omitida por límite global de VRAM ({UploadedVramBytes / (1024 * 1024)}/{maxVramBytes / (1024 * 1024)} MiB).");
                                break;
                            }
                            byte[] pixels = uploadWidth == srcWidth && uploadHeight == srcHeight
                                ? rgba : ResizeBilinear(rgba, srcWidth, srcHeight, uploadWidth, uploadHeight);
                            Texture2D? texture = null;
                            try
                            {
                                texture = new Texture2D(graphics, uploadWidth, uploadHeight, false, SurfaceFormat.Color);
                                texture.SetData(pixels);
                                UploadedVramBytes += estimatedBytes;
                                if (pixels != rgba)
                                    Console.WriteLine($"[SkinAssetResolver] {name}: textura {srcWidth}x{srcHeight} reducida a {uploadWidth}x{uploadHeight} para GPU.");
                                result = new ResolvedSkinAsset
                                {
                                    Texture = texture,
                                    ResolvedPath = candidate.Path,
                                    LogicalSize = ResolveLogicalSize(new Vector2(srcWidth, srcHeight), candidate.Hd, pairedStandardSize),
                                    SourcePixelSize = new Vector2(srcWidth, srcHeight),
                                    TexturePixelSize = new Vector2(uploadWidth, uploadHeight),
                                    Origin = SkinAssetOrigin.Skin,
                                    IsHighResolution = candidate.Hd
                                };
                                break;
                            }
                            catch
                            {
                                texture?.Dispose();
                                if (limit == 1024) throw;
                            }
                        }
                        if (result.Texture != null) break;
                    }
                    catch (Exception ex)
                    {
                        Warnings.Add($"No se pudo cargar {name}: {ex.Message}");
                        Console.WriteLine($"[SkinAssetResolver] {name}: {ex.Message}");
                    }
                }
            }
            cache[name] = result;
            return result;
        }

        internal static byte[] ResizeBilinear(byte[] source, int sourceWidth, int sourceHeight, int width, int height)
        {
            var output = new byte[checked(width * height * 4)];
            for (int y = 0; y < height; y++)
            {
                float sourceY = (y + 0.5f) * sourceHeight / height - 0.5f;
                int y0 = Math.Clamp((int)MathF.Floor(sourceY), 0, sourceHeight - 1);
                int y1 = Math.Min(y0 + 1, sourceHeight - 1);
                float fy = Math.Clamp(sourceY, 0, sourceHeight - 1) - y0;
                for (int x = 0; x < width; x++)
                {
                    float sourceX = (x + 0.5f) * sourceWidth / width - 0.5f;
                    int x0 = Math.Clamp((int)MathF.Floor(sourceX), 0, sourceWidth - 1);
                    int x1 = Math.Min(x0 + 1, sourceWidth - 1);
                    float fx = Math.Clamp(sourceX, 0, sourceWidth - 1) - x0;
                    int destination = (y * width + x) * 4;
                    int topLeft = (y0 * sourceWidth + x0) * 4;
                    int topRight = (y0 * sourceWidth + x1) * 4;
                    int bottomLeft = (y1 * sourceWidth + x0) * 4;
                    int bottomRight = (y1 * sourceWidth + x1) * 4;
                    float topWeight = 1 - fy;
                    float bottomWeight = fy;
                    float leftWeight = 1 - fx;
                    float rightWeight = fx;
                    float topLeftWeight = topWeight * leftWeight;
                    float topRightWeight = topWeight * rightWeight;
                    float bottomLeftWeight = bottomWeight * leftWeight;
                    float bottomRightWeight = bottomWeight * rightWeight;

                    float topLeftAlpha = source[topLeft + 3] / 255f;
                    float topRightAlpha = source[topRight + 3] / 255f;
                    float bottomLeftAlpha = source[bottomLeft + 3] / 255f;
                    float bottomRightAlpha = source[bottomRight + 3] / 255f;
                    float alpha = topLeftAlpha * topLeftWeight + topRightAlpha * topRightWeight
                        + bottomLeftAlpha * bottomLeftWeight + bottomRightAlpha * bottomRightWeight;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        float premultiplied = source[topLeft + channel] * topLeftAlpha * topLeftWeight
                            + source[topRight + channel] * topRightAlpha * topRightWeight
                            + source[bottomLeft + channel] * bottomLeftAlpha * bottomLeftWeight
                            + source[bottomRight + channel] * bottomRightAlpha * bottomRightWeight;
                        float straight = alpha > 0 ? premultiplied / alpha : 0;
                        output[destination + channel] = (byte)Math.Clamp((int)MathF.Round(straight), 0, 255);
                    }
                    output[destination + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255), 0, 255);
                }
            }
            return output;
        }

        internal static (int UploadWidth, int UploadHeight) ComputeUploadDimensions(int sourceWidth, int sourceHeight, int maxLimit)
        {
            int limit = Math.Max(1, maxLimit);
            return (Math.Clamp(sourceWidth, 1, limit), Math.Clamp(sourceHeight, 1, limit));
        }

        /// <summary>
        /// Decodifica la imagen a RGBA32 usando StbImageSharp como ruta rápida y GDI+ (System.Drawing.Bitmap)
        /// como fallback para formatos válidos renombrados a .png en skins de osu! (p. ej. TIFF 49 49 2A 00).
        /// </summary>
        internal static bool TryDecodeImageRgba(Stream stream, out byte[] rgba, out int width, out int height)
        {
            rgba = Array.Empty<byte>();
            width = 0;
            height = 0;

            try
            {
                if (stream.CanSeek) stream.Position = 0;
                var image = StbImageSharp.ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                if (image != null && image.Width > 0 && image.Height > 0 && image.Data is { Length: > 0 })
                {
                    rgba = image.Data;
                    width = image.Width;
                    height = image.Height;
                    return true;
                }
            }
            catch
            {
                // Fallback a GDI+ para TIFF/otros formatos soportados por osu!stable en Windows.
            }

            try
            {
                if (stream.CanSeek) stream.Position = 0;
                using var bitmap = new System.Drawing.Bitmap(stream);
                if (bitmap.Width <= 0 || bitmap.Height <= 0)
                    return false;

                int w = bitmap.Width;
                int h = bitmap.Height;
                var rect = new System.Drawing.Rectangle(0, 0, w, h);
                var data = bitmap.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    var output = new byte[checked(w * h * 4)];
                    int stride = data.Stride;
                    var row = new byte[Math.Abs(stride)];
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr srcPtr = IntPtr.Add(data.Scan0, y * stride);
                        System.Runtime.InteropServices.Marshal.Copy(srcPtr, row, 0, row.Length);
                        int dstRow = y * w * 4;
                        for (int x = 0; x < w; x++)
                        {
                            int s = x * 4;
                            int d = dstRow + x * 4;
                            // Format32bppArgb en memoria little-endian es B, G, R, A -> convertir a R, G, B, A
                            output[d] = row[s + 2];
                            output[d + 1] = row[s + 1];
                            output[d + 2] = row[s];
                            output[d + 3] = row[s + 3];
                        }
                    }
                    rgba = output;
                    width = w;
                    height = h;
                    return true;
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }
            }
            catch
            {
                return false;
            }
        }

        internal static Vector2 ResolveLogicalSize(Vector2 sourcePixelSize, bool isHighResolution, Vector2? pairedStandardSize)
        {
            if (!isHighResolution) return sourcePixelSize;
            return pairedStandardSize ?? sourcePixelSize / 2f;
        }

        internal static bool HasExpectedHighResolutionDimensions(Vector2 standardSize, Vector2 highResolutionSize)
            => highResolutionSize.X == standardSize.X * 2f && highResolutionSize.Y == standardSize.Y * 2f;

        private bool TryGetStandardLogicalSize(string name, out Vector2 logicalSize)
        {
            foreach (var candidate in CandidatePaths(name, preferHighResolution: false))
            {
                if (candidate.Hd || !File.Exists(candidate.Path)) continue;
                try
                {
                    using var stream = File.OpenRead(candidate.Path);
                    var info = StbImageSharp.ImageInfo.FromStream(stream);
                    if (info is { Width: > 0, Height: > 0 } dimensions)
                    {
                        logicalSize = new Vector2(dimensions.Width, dimensions.Height);
                        return true;
                    }
                }
                catch
                {
                    // A broken 1x companion must not prevent a valid @2x asset from loading.
                }
            }

            logicalSize = default;
            return false;
        }

        public bool HasFile(string name)
        {
            if (name.Equals("_blank", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var candidate in CandidatePaths(name))
                if (File.Exists(candidate.Path)) return true;
            return false;
        }

        private IEnumerable<(string Path, bool Hd)> CandidatePaths(string name, bool? preferHighResolution = null)
        {
            if (root == null || string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name)) yield break;
            string normalized = name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            string extension = Path.GetExtension(normalized);
            if (extension.Length > 0 && !extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)) yield break;
            string stem = extension.Length > 0 ? normalized[..^extension.Length] : normalized;
            if (stem.EndsWith("@2x", StringComparison.OrdinalIgnoreCase)) stem = stem[..^3];
            string[] extensions = extension.Length > 0 ? new[] { extension } : new[] { ".png", ".jpg", ".jpeg" };
            bool highResolutionFirst = preferHighResolution ?? preferHd;
            foreach (bool hd in ResolutionCandidates(highResolutionFirst))
            foreach (string ext in extensions)
            {
                string path = Path.GetFullPath(Path.Combine(root, stem + (hd ? "@2x" : "") + ext));
                if (path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    yield return (path, hd);
            }
        }

        internal static IEnumerable<bool> ResolutionCandidates(bool highResolution)
        {
            if (highResolution) yield return true;
            yield return false;
        }

        internal static string AnimationFrameName(string name, int index)
        {
            string extension = Path.GetExtension(name);
            return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                ? $"{name[..^extension.Length]}-{index}{extension}" : $"{name}-{index}";
        }

        public void Dispose()
        {
            foreach (var asset in cache.Values) asset.Texture?.Dispose();
            cache.Clear();
            predecoded.Clear();
            UploadedVramBytes = 0;
            blank.Dispose();
        }
    }
}
