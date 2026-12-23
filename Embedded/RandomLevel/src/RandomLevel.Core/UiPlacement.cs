using System;
using System.Collections.Generic;

namespace RandomLevel.Core
{
    /// <summary>A point in one parent's local space (Unity-free, so the conversion is testable).</summary>
    public readonly struct Point
    {
        public readonly float X;
        public readonly float Y;

        public Point(float x, float y)
        {
            X = x;
            Y = y;
        }
    }

    /// <summary>A rectangle in one parent's local space.</summary>
    public readonly struct Box
    {
        public readonly float Left;
        public readonly float Bottom;
        public readonly float Right;
        public readonly float Top;

        public Box(float left, float bottom, float right, float top)
        {
            Left = left;
            Bottom = bottom;
            Right = right;
            Top = top;
        }

        public float Width => Right - Left;
        public float Height => Top - Bottom;
        public float CenterX => (Left + Right) * 0.5f;
        public float CenterY => (Bottom + Top) * 0.5f;

        public bool IsUsable => Width > 0.0001f && Height > 0.0001f &&
                                !float.IsNaN(Left) && !float.IsNaN(Bottom) &&
                                !float.IsNaN(Right) && !float.IsNaN(Top) &&
                                !float.IsInfinity(Left) && !float.IsInfinity(Right);

        public bool Near(Box other, float tolerance)
        {
            return Math.Abs(Left - other.Left) <= tolerance && Math.Abs(Bottom - other.Bottom) <= tolerance &&
                   Math.Abs(Right - other.Right) <= tolerance && Math.Abs(Top - other.Top) <= tolerance;
        }

        /// <summary>
        /// True when this box and <paramref name="other"/> describe the same row: an absolute slack (sub-pixel
        /// noise) plus a relative slack (a fraction of the larger width). The relative part is what keeps the
        /// page's own scale/reveal animation from looking like a layout change - a row that really moves by a
        /// pixel or more is still reported as different.
        /// </summary>
        public bool SameAs(Box other, float absolute, float relative)
        {
            float tolerance = Math.Max(0f, absolute) + Math.Max(0f, relative) * Math.Max(Width, other.Width);
            return Near(other, tolerance);
        }

        public override string ToString()
        {
            return "[" + Left.ToString("0.##") + "," + Bottom.ToString("0.##") + " -> "
                   + Right.ToString("0.##") + "," + Top.ToString("0.##") + "]";
        }
    }

    /// <summary>What a placement attempt decided.</summary>
    public enum SlotResult
    {
        /// <summary>The anchor is not measurable yet (created later, page still building): retry on the next event.</summary>
        NotYet,
        /// <summary>A legal, empty slot was found and placed.</summary>
        Placed,
        /// <summary>Every slot up to the bound is taken, or the clamp pushed the box onto another button: no legal slot.</summary>
        Blocked
    }

    /// <summary>
    /// Where an injected native button goes relative to an existing one. Pure geometry, so the "one row below the
    /// copy button" and "right of the deploy button" rules are regression-tested without Unity.
    ///
    /// Three rules, all of them learned from what the page actually does rather than from a constant:
    ///   * every rectangle is an axis-aligned box built from <b>four corners</b> transformed into the clone's parent
    ///     space (<see cref="FromCorners"/>), so a non-centred pivot, a scaled row or a different parent cannot
    ///     shift the numbers;
    ///   * the row pitch is <b>measured</b> from the live rows of the same column; 80px is only a fallback for a
    ///     column that has no other row to measure (see <see cref="RowPitch"/>);
    ///   * "no legal slot" is a result, not an exception: a full column, or a clamp that would push the box onto
    ///     another button, reports <see cref="SlotResult.Blocked"/> and the caller keeps the entry hidden.
    /// </summary>
    public static class UiPlacement
    {
        /// <summary>
        /// Last-resort gap, used only when the row/column around the anchor has no sibling to measure (a page
        /// that has nothing but the anchor). The real gutters are measured - see <see cref="NativeGutter"/>.
        /// </summary>
        public const float Gap = 6f;

        /// <summary>
        /// Fallback row pitch only: the value the settings page steps its sub-menu offset by. It is never assumed
        /// to be the pitch of the copy-lobby-id button - that one is measured from the live column first.
        /// </summary>
        public const float NativeRowPitch = 80f;

        /// <summary>Padding used when asking whether a native slot is already taken.</summary>
        public const float RowPadding = 4f;

        /// <summary>Tight axis-aligned box of four corners already expressed in the target space.</summary>
        public static Box FromCorners(Point a, Point b, Point c, Point d)
        {
            float left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
            float right = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
            float bottom = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
            float top = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
            return new Box(left, bottom, right, top);
        }

        /// <summary>Directly under <paramref name="anchor"/>, same width, gap below its bottom edge.</summary>
        public static Box Below(Box anchor, float height, float gap)
        {
            float top = anchor.Bottom - Math.Abs(gap);
            return new Box(anchor.Left, top - height, anchor.Right, top);
        }

        /// <summary>Directly to the right of <paramref name="anchor"/>, keeping the given height.</summary>
        public static Box Right(Box anchor, float width, float height, float gap)
        {
            float left = anchor.Right + Math.Abs(gap);
            return new Box(left, anchor.CenterY - height * 0.5f, left + width, anchor.CenterY + height * 0.5f);
        }

        /// <summary>
        /// The slot directly to the right of <paramref name="anchor"/> on its own row: the anchor's exact height
        /// and both edges (top and bottom), one gap away from its right edge. <paramref name="gap"/> is an edge
        /// gap, not a centre-to-centre pitch - the entry must sit the native gutter away, not a whole button
        /// width away (which is what the old <c>width + Gap</c> pitch produced).
        /// </summary>
        public static Box SlotRight(Box anchor, float width, float gap)
        {
            float left = anchor.Right + Math.Abs(gap);
            return new Box(left, anchor.Bottom, left + width, anchor.Top);
        }

        /// <summary>
        /// The gutter the page itself uses around <paramref name="anchor"/>, measured from the live buttons:
        /// for a button on the same row it is the horizontal space between the two rectangles, for a button in
        /// the same column the vertical space (the page uses one spacing for both). The smallest positive one
        /// wins, so a single tight pair fixes the value; two touching rectangles (gap 0) are not a gutter, and
        /// <paramref name="fallback"/> is used when the anchor has no positive gap to measure.
        /// </summary>
        public static float NativeGutter(Box anchor, IReadOnlyList<Box> others, float fallback)
        {
            if (!anchor.IsUsable || others == null) return fallback;
            float best = float.MaxValue;
            for (int i = 0; i < others.Count; i++)
            {
                Box other = others[i];
                if (!other.IsUsable) continue;
                // The anchor is part of the caller's obstacle set; it is not a sibling and its own edges must
                // never be measured as a gutter.
                if (Overlaps(anchor, other, 0f)) continue;
                if (SameRow(anchor, other))
                {
                    float horizontal = Math.Min(Math.Abs(other.Left - anchor.Right), Math.Abs(anchor.Left - other.Right));
                    if (horizontal > 0.01f && horizontal < best) best = horizontal;
                    continue;
                }
                if (SameColumn(anchor, other))
                {
                    float vertical = Math.Min(Math.Abs(other.Bottom - anchor.Top), Math.Abs(anchor.Bottom - other.Top));
                    if (vertical > 0.01f && vertical < best) best = vertical;
                }
            }
            return best == float.MaxValue ? fallback : best;
        }

        /// <summary>True when both rectangles sit on the same row (they share at least half the narrower height).</summary>
        public static bool SameRow(Box a, Box b)
        {
            if (!a.IsUsable || !b.IsUsable) return false;
            float overlap = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
            float shorter = Math.Min(a.Height, b.Height);
            return overlap > 0f && overlap >= shorter * 0.5f;
        }

        /// <summary>Shifts <paramref name="anchor"/> by a parent-space delta - the box a twin of the anchor lands on.</summary>
        public static Box Shifted(Box anchor, float dx, float dy)
        {
            return new Box(anchor.Left + dx, anchor.Bottom + dy, anchor.Right + dx, anchor.Top + dy);
        }

        /// <summary>True when both rectangles sit in the same column (they share at least half the narrower width).</summary>
        public static bool SameColumn(Box a, Box b)
        {
            if (!a.IsUsable || !b.IsUsable) return false;
            float overlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
            float narrower = Math.Min(a.Width, b.Width);
            return overlap > 0f && overlap >= narrower * 0.5f;
        }

        /// <summary>
        /// The row pitch the column is actually using: the smallest positive centre-to-centre distance from
        /// <paramref name="anchor"/> to another row of the same column. Falls back to <paramref name="fallback"/>
        /// when the column has no other row, which is the only case the 80px constant is used for.
        /// </summary>
        public static float RowPitch(Box anchor, IReadOnlyList<Box> column, float fallback)
        {
            if (!anchor.IsUsable || column == null) return fallback;
            float pitch = float.MaxValue;
            for (int i = 0; i < column.Count; i++)
            {
                Box other = column[i];
                if (!other.IsUsable) continue;
                if (!SameColumn(anchor, other)) continue;
                float distance = anchor.CenterY - other.CenterY;
                if (distance <= 0.0001f) continue;
                if (distance < pitch) pitch = distance;
            }
            return pitch == float.MaxValue ? fallback : pitch;
        }

        /// <summary>One native slot below the anchor: same width and height, one pitch down (centre to centre).</summary>
        public static Box SlotBelow(Box anchor, float pitch)
        {
            float step = Math.Abs(pitch);
            return new Box(anchor.Left, anchor.Bottom - step, anchor.Right, anchor.Top - step);
        }
        /// <summary>One native slot above the anchor: same width and height, one pitch up (centre to centre).</summary>
        public static Box SlotAbove(Box anchor, float pitch)
        {
            float step = Math.Abs(pitch);
            return new Box(anchor.Left, anchor.Bottom + step, anchor.Right, anchor.Top + step);
        }

        /// <summary>
        /// The row pitch of the column <b>above</b> the anchor: the smallest positive centre-to-centre distance to
        /// another row of the same column. Falls back to <paramref name="fallback"/> when there is no row above.
        /// </summary>
        public static float RowPitchAbove(Box anchor, IReadOnlyList<Box> column, float fallback)
        {
            if (!anchor.IsUsable || column == null) return fallback;
            float pitch = float.MaxValue;
            for (int i = 0; i < column.Count; i++)
            {
                Box other = column[i];
                if (!other.IsUsable) continue;
                if (!SameColumn(anchor, other)) continue;
                float distance = other.CenterY - anchor.CenterY;
                if (distance <= 0.0001f) continue;
                if (distance < pitch) pitch = distance;
            }
            return pitch == float.MaxValue ? fallback : pitch;
        }

        /// <summary>True when <paramref name="candidate"/> touches no obstacle (with the given padding).</summary>
        /// <summary>True when <paramref name="candidate"/> touches no obstacle (with the given padding).</summary>
        public static bool Fits(Box candidate, IReadOnlyList<Box> obstacles, float padding)
        {
            if (!candidate.IsUsable) return false;
            if (obstacles == null) return true;
            for (int i = 0; i < obstacles.Count; i++)
            {
                if (!obstacles[i].IsUsable) continue;
                if (Overlaps(candidate, obstacles[i], padding)) return false;
            }
            return true;
        }

        /// <summary>
        /// Walks one row at a time from the slot directly below the anchor until an empty row is found, then clamps
        /// into <paramref name="bounds"/> and checks the clamped box again: a clamp that pushes the entry onto
        /// another button is not a valid placement, it is <see cref="SlotResult.Blocked"/>.
        /// </summary>
        public static SlotResult TrySlotBelow(Box anchor, float pitch, float padding, IReadOnlyList<Box> obstacles,
            int maxSlots, Box bounds, out Box placed, out int skipped)
        {
            placed = default;
            skipped = 0;
            if (!anchor.IsUsable) return SlotResult.NotYet;
            float step = Math.Abs(pitch);
            if (step <= 0.0001f) step = NativeRowPitch;

            Box candidate = SlotBelow(anchor, step);
            int slots = Math.Max(1, maxSlots);
            for (int slot = 0; slot < slots; slot++)
            {
                if (Fits(candidate, obstacles, padding))
                {
                    Box clamped = ClampInto(candidate, bounds);
                    // A row below the anchor must stay below it: a page edge that would push the entry *above* the
                    // copy button is not a legal slot, it is the next row to try (and eventually Blocked). The
                    // overlap test alone would not catch it - a clamped box can sit above the anchor without
                    // touching it.
                    bool aboveAnchor = clamped.Top > anchor.Top - 0.001f;
                    if (!aboveAnchor && Fits(clamped, obstacles, padding))
                    {
                        placed = clamped;
                        return SlotResult.Placed;
                    }
                    // The clamp pushed it onto another button, onto the anchor, or above it: keep walking instead
                    // of handing out an illegal rectangle.
                }
                candidate = new Box(candidate.Left, candidate.Bottom - step, candidate.Right, candidate.Top - step);
                skipped++;
            }
            return SlotResult.Blocked;
        }

        /// <summary>
        /// Walks one row at a time from the slot directly above the anchor until an empty row is found, clamps into
        /// <paramref name="bounds"/> and re-checks the clamped box. The mirror rule of <see cref="TrySlotBelow"/>:
        /// a clamped row that would end up on or below the anchor is not a legal "above" slot, so the walk continues
        /// upwards (and eventually reports <see cref="SlotResult.Blocked"/>). Horizontal position is preserved, so the
        /// entry stays in the anchor's own column.
        /// </summary>
        public static SlotResult TrySlotAbove(Box anchor, float pitch, float padding, IReadOnlyList<Box> obstacles,
            int maxSlots, Box bounds, out Box placed, out int skipped)
        {
            placed = default;
            skipped = 0;
            if (!anchor.IsUsable) return SlotResult.NotYet;
            float step = Math.Abs(pitch);
            if (step <= 0.0001f) step = NativeRowPitch;

            Box candidate = SlotAbove(anchor, step);
            int slots = Math.Max(1, maxSlots);
            for (int slot = 0; slot < slots; slot++)
            {
                if (Fits(candidate, obstacles, padding))
                {
                    Box clamped = ClampInto(candidate, bounds);
                    bool belowAnchor = clamped.Bottom < anchor.Top - 0.001f;
                    if (!belowAnchor && Fits(clamped, obstacles, padding))
                    {
                        placed = clamped;
                        return SlotResult.Placed;
                    }
                }
                candidate = new Box(candidate.Left, candidate.Bottom + step, candidate.Right, candidate.Top + step);
                skipped++;
            }
            return SlotResult.Blocked;
        }

        /// <summary>
        /// The nearest legal row within a bounded distance of <paramref name="anchor"/>, searched alternately above
        /// and below it (nearest first; the row above wins a tie). This is the rundown column's rule, and it exists
        /// because the page's own left column is crowded: the 1.0.4 Survival log shows the row directly above the
        /// matchmake button taken by the "选择行动" row and the two rows below it taken by the window's copy/join
        /// rows, while the third row below was empty - "one row above, then one row below" could only ever report
        /// <see cref="SlotResult.Blocked"/> there, which the player sees as "the button is missing".
        ///
        /// Two deliberate differences from <see cref="TrySlotAbove"/>/<see cref="TrySlotBelow"/>:
        ///   * <b>no clamping</b>. A clamped row is not the row the page draws: the old path squeezed the entry into the
        ///     ~5.5 units left between the anchor's top edge and the page edge (log <c>:2501</c> placed the clone at
        ///     376.64..418.84 against an anchor whose top is 371.1, i.e. a full-height row pressed against the anchor)
        ///     and turned the page's own reveal animation into a random Blocked/Placed flicker;
        ///   * <b>bounds only count while they can count</b> - see <see cref="BoundsHoldTheAnchor"/>. The rect the
        ///     page reports is the page transformed into the clone's parent space, and that parent is still scaled
        ///     while the page reveals (measured page tops 181..607 around an anchor at 371 in one session), so a
        ///     rect that does not even contain the anchor's own row is treated as unmeasured.
        /// </summary>
        public static SlotResult TrySlotNear(Box anchor, float pitchAbove, float pitchBelow, float padding,
            IReadOnlyList<Box> obstacles, int maxAbove, int maxBelow, Box bounds, out Box placed, out int skipped,
            out int rowsUp)
        {
            placed = default;
            skipped = 0;
            rowsUp = 0;
            if (!anchor.IsUsable) return SlotResult.NotYet;
            float up = Math.Abs(pitchAbove);
            if (up <= 0.0001f) up = NativeRowPitch;
            float down = Math.Abs(pitchBelow);
            if (down <= 0.0001f) down = NativeRowPitch;
            int above = Math.Max(0, maxAbove);
            int below = Math.Max(0, maxBelow);
            if (above == 0 && below == 0) return SlotResult.Blocked;
            bool bounded = BoundsHoldTheAnchor(anchor, bounds);

            int steps = Math.Max(above, below);
            for (int step = 1; step <= steps; step++)
            {
                if (step <= above)
                {
                    Box candidate = SlotAbove(anchor, up * step);
                    if (Accepts(candidate, padding, obstacles, bounds, bounded))
                    {
                        placed = candidate;
                        rowsUp = step;
                        return SlotResult.Placed;
                    }
                    skipped++;
                }
                if (step <= below)
                {
                    Box candidate = SlotBelow(anchor, down * step);
                    if (Accepts(candidate, padding, obstacles, bounds, bounded))
                    {
                        placed = candidate;
                        rowsUp = 0;
                        return SlotResult.Placed;
                    }
                    skipped++;
                }
            }
            return SlotResult.Blocked;
        }

        /// <summary>One candidate row: empty, and inside the page when the page rect really bounds this column.</summary>
        private static bool Accepts(Box candidate, float padding, IReadOnlyList<Box> obstacles, Box bounds, bool bounded)
        {
            if (!candidate.IsUsable) return false;
            if (!Fits(candidate, obstacles, padding)) return false;
            return !bounded || InsideVertically(candidate, bounds, 0.5f);
        }

        /// <summary>
        /// True when <paramref name="bounds"/> can bound this column <b>vertically</b>: at least half of the anchor's own
        /// row lies inside it.
        ///
        /// Deliberately the vertical axis only. The rect the page reports is the page measured in the clone's parent
        /// space while that parent is still being scaled by the reveal, and in the 1.0.4 log its horizontal extent does
        /// not even contain the left column (x -336..1583 around a column at -121..121), so x cannot be a limit - only
        /// the placement's vertical band is checked (see <see cref="InsideVertically"/>). A rect that fails this test is
        /// treated as <b>unmeasured</b> by <see cref="TrySlotNear"/>, never as "no space".
        /// </summary>
        public static bool BoundsHoldTheAnchor(Box anchor, Box bounds)
        {
            if (!anchor.IsUsable || !bounds.IsUsable) return false;
            float overlap = Math.Min(anchor.Top, bounds.Top) - Math.Max(anchor.Bottom, bounds.Bottom);
            return overlap >= anchor.Height * 0.5f;
        }

        /// <summary>True when the row lies entirely inside the vertical band of <paramref name="bounds"/>.</summary>
        public static bool InsideVertically(Box candidate, Box bounds, float tolerance)
        {
            if (!candidate.IsUsable || !bounds.IsUsable) return true;
            float slack = Math.Max(0f, tolerance);
            return candidate.Top <= bounds.Top + slack && candidate.Bottom >= bounds.Bottom - slack;
        }

        /// <summary>
        /// Same idea along a row, for the lobby deploy button. <paramref name="gap"/> is the edge gap from the
        /// anchor's right edge (<see cref="SlotRight"/>); skipped columns step one full button width plus that
        /// gap, so a button that already owns our slot is stepped over instead of being overlapped.
        /// </summary>
        public static SlotResult TrySlotRight(Box anchor, float width, float gap, float padding,
            IReadOnlyList<Box> obstacles, int maxSlots, Box bounds, out Box placed, out int skipped)
        {
            placed = default;
            skipped = 0;
            if (!anchor.IsUsable) return SlotResult.NotYet;
            float edge = Math.Abs(gap);
            float stride = Math.Abs(width) + edge;
            if (stride <= 0.0001f) stride = Math.Max(1f, Math.Abs(width));

            Box candidate = SlotRight(anchor, width, edge);
            int slots = Math.Max(1, maxSlots);
            for (int slot = 0; slot < slots; slot++)
            {
                if (Fits(candidate, obstacles, padding))
                {
                    if (bounds.IsUsable && bounds.Width + 0.001f < Math.Abs(width))
                    {
                        // The page cannot hold a row of this width at all: report Blocked. Never shove the entry
                        // onto another row and never shrink it to fit.
                        return SlotResult.Blocked;
                    }
                    // The row is fixed: a moving page edge may only push the entry sideways, never up or down -
                    // the row it belongs to is the deploy button's own row.
                    Box contained = ClampHorizontally(candidate, bounds);
                    // Always re-check the contained box, even when it did not move: the fast path used to skip the
                    // check on the assumption "no movement means it already fitted", which is only true while the
                    // candidate really is the one that fitted. Losing the shortcut also means a clamp that slides
                    // the entry back over the anchor (or another button) can never be reported as Placed.
                    if (Fits(contained, obstacles, padding))
                    {
                        placed = contained;
                        return SlotResult.Placed;
                    }
                }
                candidate = new Box(candidate.Left + stride, candidate.Bottom, candidate.Right + stride, candidate.Top);
                skipped++;
            }
            return SlotResult.Blocked;
        }
        /// <summary>
        /// Keeps <paramref name="box"/> inside <paramref name="bounds"/> on the horizontal axis only. Used for a
        /// row placement: the entry has to stay level with the button it belongs to, so a page edge that cannot
        /// hold it slides it sideways (or the caller reports Blocked) instead of pushing it onto another row -
        /// which is exactly how a drifting page bottom (103.51 instead of 20) moved the lobby entry one row up.
        /// </summary>
        public static Box ClampHorizontally(Box box, Box bounds)
        {
            if (!box.IsUsable || !bounds.IsUsable) return box;
            if (box.Width > bounds.Width) return box;
            float left = box.Left;
            if (left < bounds.Left) left = bounds.Left;
            if (left + box.Width > bounds.Right) left = bounds.Right - box.Width;
            return new Box(left, box.Bottom, left + box.Width, box.Top);
        }

        /// <summary>
        /// First free slot going downwards from <paramref name="start"/>; a blocked slot moves the candidate down
        /// by exactly one row pitch. Bounded by <paramref name="maxSlots"/>, and <paramref name="skipped"/> reports
        /// how many rows were skipped. Kept for callers that only need the geometry (no legallity verdict).
        /// </summary>
        public static Box FirstFreeSlotBelow(Box start, float pitch, float padding, IReadOnlyList<Box> obstacles,
            int maxSlots, out int skipped)
        {
            float step = Math.Abs(pitch);
            if (step <= 0.0001f) step = NativeRowPitch;
            Box candidate = start;
            skipped = 0;
            int slots = Math.Max(1, maxSlots);
            for (int slot = 0; slot < slots; slot++)
            {
                if (Fits(candidate, obstacles, padding)) return candidate;
                candidate = new Box(candidate.Left, candidate.Bottom - step, candidate.Right, candidate.Top - step);
                skipped++;
            }
            return candidate;
        }

        /// <summary>Same idea going rightwards, one pitch per step; used for the lobby row.</summary>
        public static Box FirstFreeSlotRight(Box start, float pitch, float padding, IReadOnlyList<Box> obstacles,
            int maxSlots, out int skipped)
        {
            float step = Math.Abs(pitch);
            if (step <= 0.0001f) step = NativeRowPitch;
            Box candidate = start;
            skipped = 0;
            int slots = Math.Max(1, maxSlots);
            for (int slot = 0; slot < slots; slot++)
            {
                if (Fits(candidate, obstacles, padding)) return candidate;
                candidate = new Box(candidate.Left + step, candidate.Bottom, candidate.Right + step, candidate.Top);
                skipped++;
            }
            return candidate;
        }

        /// <summary>
        /// First free slot going downwards from <paramref name="start"/>; a blocked slot moves the candidate
        /// below that obstacle. Bounded by <paramref name="maxSteps"/> so a crowded page can never push the
        /// button off into space.
        /// </summary>
        public static Box FirstFreeBelow(Box start, float padding, IReadOnlyList<Box> obstacles, int maxSteps)
        {
            Box candidate = start;
            int steps = Math.Max(1, maxSteps);
            for (int step = 0; step < steps; step++)
            {
                if (Fits(candidate, obstacles, padding)) return candidate;
                Box? hit = FirstOverlap(candidate, padding, obstacles);
                if (!hit.HasValue) return candidate;
                float newTop = hit.Value.Bottom - Math.Abs(padding);
                float shift = candidate.Top - newTop;
                if (shift <= 0.0001f) shift = candidate.Height + Math.Abs(padding);
                candidate = new Box(candidate.Left, candidate.Bottom - shift, candidate.Right, candidate.Top - shift);
            }
            return candidate;
        }

        /// <summary>Same idea going rightwards; used for the lobby row.</summary>
        public static Box FirstFreeRight(Box start, float padding, IReadOnlyList<Box> obstacles, int maxSteps)
        {
            Box candidate = start;
            int steps = Math.Max(1, maxSteps);
            for (int step = 0; step < steps; step++)
            {
                if (Fits(candidate, obstacles, padding)) return candidate;
                Box? hit = FirstOverlap(candidate, padding, obstacles);
                if (!hit.HasValue) return candidate;
                float push = (hit.Value.Right + Math.Abs(padding)) - candidate.Left;
                if (push <= 0.0001f) push = candidate.Width + Math.Abs(padding);
                candidate = new Box(candidate.Left + push, candidate.Bottom, candidate.Right + push, candidate.Top);
            }
            return candidate;
        }

        /// <summary>
        /// Keeps <paramref name="box"/> inside <paramref name="bounds"/> on the vertical axis, so a crowded
        /// page pushes the entry up instead of letting it slide off screen. Horizontal position is preserved.
        /// <paramref name="bounds"/> must be expressed in the same space as <paramref name="box"/>; the caller
        /// supplies the page's real rectangle (transformed), never an intermediate container's.
        /// </summary>
        public static Box ClampInto(Box box, Box bounds)
        {
            if (!box.IsUsable || !bounds.IsUsable) return box;
            if (box.Height > bounds.Height) return box;
            float top = box.Top;
            if (top > bounds.Top) top = bounds.Top;
            if (top - box.Height < bounds.Bottom) top = bounds.Bottom + box.Height;
            return new Box(box.Left, top - box.Height, box.Right, top);
        }

        public static bool Overlaps(Box a, Box b, float padding)
        {
            float pad = Math.Abs(padding);
            return a.Left < b.Right + pad && b.Left < a.Right + pad &&
                   a.Bottom < b.Top + pad && b.Bottom < a.Top + pad;
        }

        private static Box? FirstOverlap(Box candidate, float padding, IReadOnlyList<Box> obstacles)
        {
            if (obstacles == null) return null;
            for (int i = 0; i < obstacles.Count; i++)
            {
                if (!obstacles[i].IsUsable) continue;
                if (Overlaps(candidate, obstacles[i], padding)) return obstacles[i];
            }
            return null;
        }
    }
}
