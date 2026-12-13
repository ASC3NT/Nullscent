#nullable enable

using System;
using Microsoft.Xna.Framework;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.Skin;

namespace Nullscent.Rulesets.Mania.UI.Drawables
{
    /// <summary>Pure geometry and clock rules shared by the long-note renderer and tests.</summary>
    internal static class LongNoteRenderRules
    {
        public static bool ShouldDrawHead(bool headJudged, LongNoteState state, bool keepAtReceptorWhileHolding = false) =>
            !headJudged || state == LongNoteState.Broken
                || (keepAtReceptorWhileHolding && state == LongNoteState.Holding);

        public static float GetPieceHeight(SkinSpriteMetrics metrics, float logicalWidth, float logicalHeight,
            float drawWidth, float columnWidth, float layoutScale, float noteHeightScale)
        {
            float aspect = logicalHeight / logicalWidth;
            float height = metrics.HeightMode switch
            {
                SpriteHeightMode.LogicalTextureHeight => logicalHeight * layoutScale,
                SpriteHeightMode.ReferenceWidthAspect when metrics.ReferenceWidth > 0f =>
                    metrics.ReferenceWidth * layoutScale * aspect,
                SpriteHeightMode.LaneWidthFraction => columnWidth * metrics.HeightValue,
                _ => drawWidth * aspect
            };
            return height * noteHeightScale;
        }

        public static (int TopY, int BottomY) OffsetBodySpan(int topY, int bottomY, int offsetY) =>
            (topY + offsetY, bottomY + offsetY);

        public static (int TopY, int BottomY) GetVisibleBodySpan(int topY, int bottomY,
            int viewTop, int viewBottom, int? receptorY, bool downScroll)
        {
            if (receptorY.HasValue)
            {
                if (downScroll) viewBottom = Math.Min(viewBottom, receptorY.Value);
                else viewTop = Math.Max(viewTop, receptorY.Value);
            }
            return (Math.Max(topY, viewTop), Math.Min(bottomY, viewBottom));
        }

        public static bool ShouldFreezeHead(LongNoteState state, bool heldContinuously, double time, double startTime) =>
            state == LongNoteState.Holding && heldContinuously && time >= startTime;

        public static int GetHeldMaskBoundary(int receptorY, int headHeight, int headOffsetY, float connectionRatio, bool downScroll)
        {
            int depth = (int)MathF.Round(headHeight * NormalizeAnchorRatio(connectionRatio));
            int join = receptorY + headOffsetY + (downScroll ? -depth : depth);
            return downScroll ? Math.Min(receptorY, join) : Math.Max(receptorY, join);
        }

        public static (int TopY, int BottomY) GetBodySpan(int headY, int tailY, int headHeight, int tailHeight,
            bool downScroll, float headConnectionRatio, float tailConnectionRatio)
        {
            float headRatio = NormalizeAnchorRatio(headConnectionRatio);
            float tailRatio = NormalizeAnchorRatio(tailConnectionRatio);
            float headConnection = downScroll
                ? headY - Math.Max(0, headHeight) * headRatio
                : headY + Math.Max(0, headHeight) * headRatio;
            float tailConnection = downScroll
                ? tailY + Math.Max(0, tailHeight) * tailRatio
                : tailY - Math.Max(0, tailHeight) * tailRatio;

            float top = downScroll ? tailConnection : headConnection;
            float bottom = downScroll ? headConnection : tailConnection;
            if (bottom < top)
            {
                // The cap joins already overlap. Reversing them would invent an
                // extra strip of body inside the caps on a very short hold.
                int join = (int)MathF.Round(top + (bottom - top) / 2);
                return (join, join);
            }
            return ((int)MathF.Round(top), (int)MathF.Round(bottom));
        }

        public static double BodyAnimationElapsedMs(LongNoteState state, double currentTime,
            double headHitTime, double tailReleaseTime, bool headWasHit,
            HoldBodyAnimationReleaseMode releaseMode)
        {
            if (state == LongNoteState.Holding)
                return Math.Max(0, currentTime - headHitTime);

            if (releaseMode == HoldBodyAnimationReleaseMode.FreezeAtRelease
                && (state == LongNoteState.Broken || state == LongNoteState.Finished)
                && headWasHit && tailReleaseTime >= headHitTime)
                return Math.Max(0, tailReleaseTime - headHitTime);

            return 0;
        }

        public static double ResolveAnimationEndTime(LongNoteState state, double headHitTime,
            double tailReleaseTime, double noteEndTime, bool headWasHit)
        {
            // An auto-judged held tail reaches Finished without a physical key-release timestamp.
            // Keep its body animation at the charted tail instead of resetting it to frame zero.
            if (state == LongNoteState.Finished && headWasHit
                && tailReleaseTime < headHitTime && double.IsFinite(noteEndTime))
                return noteEndTime;

            return tailReleaseTime;
        }

        public static bool TileFromTop(NoteBodyRenderMode mode, bool downScroll) => mode switch
        {
            // In downscroll, a hold starts at the lower head and ends at the upper tail.
            // Upscroll mirrors those physical positions. Keep the semantic anchor
            // (head or tail) fixed while mapping it to the current screen edge.
            NoteBodyRenderMode.TileFromHead => !downScroll,
            NoteBodyRenderMode.TileFromTail => downScroll,
            _ => true
        };

        public static int TileOriginY(int bodyTopY, int bodyBottomY, int blockHeight,
            NoteBodyRenderMode mode, bool downScroll, int tileIndex)
        {
            if (blockHeight <= 0) throw new ArgumentOutOfRangeException(nameof(blockHeight));
            if (tileIndex < 0) throw new ArgumentOutOfRangeException(nameof(tileIndex));
            return TileFromTop(mode, downScroll)
                ? bodyTopY + tileIndex * blockHeight
                : bodyBottomY - (tileIndex + 1) * blockHeight;
        }

        public static int MaxTileSegmentHeight(int y, int requestedHeight, int bodyTopY, int bodyBottomY,
            int blockHeight, NoteBodyRenderMode mode, bool downScroll)
        {
            if (requestedHeight <= 0) return 0;
            if (blockHeight <= 0 || bodyBottomY <= bodyTopY) return requestedHeight;

            int tileIndex = GetTileIndex(y, bodyTopY, bodyBottomY, blockHeight, mode, downScroll);
            int tileOriginY = TileOriginY(bodyTopY, bodyBottomY, blockHeight, mode, downScroll, tileIndex);
            int offsetWithinTile = Math.Max(0, y - tileOriginY);
            return Math.Min(requestedHeight, Math.Max(1, blockHeight - offsetWithinTile));
        }

        public static bool TryClipTailToReceptor(Rectangle tailDestination, int receptorY, bool downScroll,
            int textureWidth, int textureHeight, bool flipVertically,
            out Rectangle visibleDestination, out Rectangle source)
        {
            visibleDestination = default;
            source = default;
            if (textureWidth <= 0 || textureHeight <= 0 || tailDestination.Width <= 0 || tailDestination.Height <= 0)
                return false;

            int visibleTop = downScroll ? tailDestination.Top : Math.Max(tailDestination.Top, receptorY);
            int visibleBottom = downScroll ? Math.Min(tailDestination.Bottom, receptorY) : tailDestination.Bottom;
            if (visibleBottom <= visibleTop)
                return false;

            double topFraction = (visibleTop - tailDestination.Top) / (double)tailDestination.Height;
            double bottomFraction = (visibleBottom - tailDestination.Top) / (double)tailDestination.Height;
            double sourceTopFraction = flipVertically ? 1d - bottomFraction : topFraction;
            double sourceBottomFraction = flipVertically ? 1d - topFraction : bottomFraction;
            int sourceTop = (int)Math.Floor(sourceTopFraction * textureHeight);
            int sourceBottom = (int)Math.Ceiling(sourceBottomFraction * textureHeight);
            sourceTop = Math.Clamp(sourceTop, 0, textureHeight - 1);
            sourceBottom = Math.Clamp(sourceBottom, sourceTop + 1, textureHeight);

            visibleDestination = new Rectangle(tailDestination.X, visibleTop,
                tailDestination.Width, visibleBottom - visibleTop);
            source = new Rectangle(0, sourceTop, textureWidth, sourceBottom - sourceTop);
            return true;
        }

        public static (int Y, int Height) GetTileSourceRange(int y, int height, int bodyTopY, int bodyBottomY,
            int blockHeight, int textureHeight, NoteBodyRenderMode mode, bool downScroll, bool flipVertically)
        {
            if (height <= 0 || blockHeight <= 0 || textureHeight <= 0)
                return (0, Math.Max(1, textureHeight));

            int tileIndex = GetTileIndex(y, bodyTopY, bodyBottomY, blockHeight, mode, downScroll);
            int tileOriginY = TileOriginY(bodyTopY, bodyBottomY, blockHeight, mode, downScroll, tileIndex);
            int offsetWithinTile = Math.Clamp(y - tileOriginY, 0, blockHeight - 1);
            int displaySourceY = flipVertically
                ? Math.Max(0, blockHeight - offsetWithinTile - height)
                : offsetWithinTile;

            return GetSourceRows(displaySourceY, height, blockHeight, textureHeight);
        }

        public static (int Y, int Height) GetStretchSourceRange(int y, int height, int bodyTopY, int bodyBottomY,
            int textureHeight, bool flipVertically)
        {
            int offset = flipVertically ? bodyBottomY - y - height : y - bodyTopY;
            return GetSourceRows(offset, height, bodyBottomY - bodyTopY, textureHeight);
        }

        private static (int Y, int Height) GetSourceRows(int displaySourceY, int height, int displayHeight, int textureHeight)
        {
            double sourcePixelsPerDisplayPixel = textureHeight / (double)displayHeight;
            int sourceY = (int)Math.Floor(displaySourceY * sourcePixelsPerDisplayPixel);
            int sourceBottom = (int)Math.Ceiling((displaySourceY + height) * sourcePixelsPerDisplayPixel);
            sourceY = Math.Clamp(sourceY, 0, textureHeight - 1);
            sourceBottom = Math.Clamp(sourceBottom, sourceY + 1, textureHeight);
            return (sourceY, sourceBottom - sourceY);
        }

        private static int GetTileIndex(int y, int bodyTopY, int bodyBottomY, int blockHeight,
            NoteBodyRenderMode mode, bool downScroll)
        {
            if (TileFromTop(mode, downScroll))
                return Math.Max(0, (y - bodyTopY) / blockHeight);

            int distanceFromBottom = Math.Max(1, bodyBottomY - y);
            return Math.Max(0, (distanceFromBottom - 1) / blockHeight);
        }

        private static float NormalizeAnchorRatio(float value) =>
            float.IsFinite(value) ? Math.Clamp(value, 0f, 0.5f) : 0f;
    }
}
