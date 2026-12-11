using System;
using System.Collections.Generic;
using System.Linq;

namespace FsmEditor.Core
{
    public struct RectD
    {
        public double X, Y, W, H;

        public RectD(double x, double y, double w, double h)
        {
            X = x;
            Y = y;
            W = w;
            H = h;
        }

        public double Right => X + W;
        public double Bottom => Y + H;

        public bool Contains(PointD p) => p.X >= X && p.X <= X + W && p.Y >= Y && p.Y <= Y + H;

        public static RectD FromPoints(PointD a, PointD b) =>
            new RectD(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }

    /// <summary>The area of a region inside its composite state.</summary>
    public sealed class RegionRect
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public RectD Rect;
    }

    public enum TextAnchor { Start, Middle, End }

    public struct LabelPlacement
    {
        public double X, Y;
        public TextAnchor Anchor;
        /// <summary>The label sits above the line, so a stacked label grows upward.</summary>
        public bool Up;
    }

    /// <summary>
    /// Diagram geometry shared by the canvas, the SVG export and the XMI writer
    /// (region shapes): compartments, regions, borders, routes and labels.
    /// </summary>
    public static class Geometry
    {
        public const double Grid = 10;
        public const double LabelLineHeight = 13;

        /// <summary>Baseline of line <paramref name="i"/> of a label of <paramref name="count"/> stacked lines.</summary>
        public static double LabelLineY(LabelPlacement lp, int i, int count) =>
            lp.Y + (i - (lp.Up ? count - 1 : 0)) * LabelLineHeight;
        public const double NameHeight = 24;
        public const double LineHeight = 14;

        public static double Snap(double n) => Num.Round(n / Grid) * Grid;

        public static double Clamp(double n, double min, double max) => Math.Max(min, Math.Min(max, n));

        /// <summary>
        /// Measures text for wrapping a state's internal activities. The estimate by default; the editor's
        /// canvas sets it to the real font metrics. The XMI writer always uses the estimate, so its output
        /// doesn't depend on the font.
        /// </summary>
        public static Func<string, double> TextMeasure = EstimateLabelWidth;

        /// <summary>The internal activities of a state as drawn: each line wrapped to the width of the state.</summary>
        public static List<string> ActivityRows(FsmModel model, Vertex v, Func<string, double> measure = null) =>
            ActivityRowItems(model, v, measure).Select(r => r.Text).ToList();

        /// <summary><see cref="ActivityRows"/> with the color of each row (null: the default).</summary>
        public static List<(string Text, string Color)> ActivityRowItems(FsmModel model, Vertex v, Func<string, double> measure = null)
        {
            measure = measure ?? TextMeasure;
            var rows = new List<(string, string)>();
            foreach (var (line, color) in Labels.ActivityItems(model, v))
            {
                foreach (var row in CommentLines(line, v.W - 16, measure)) rows.Add((row, color));
            }
            return rows;
        }

        /// <summary>
        /// Whether a state's invariant is shown under its name, in square brackets (a protocol state's, UML 14.4.4.1);
        /// another state's is shown below it, in braces.
        /// </summary>
        public static bool InvariantInside(FsmModel model, Vertex v) => v.Invariant.Length > 0 && model.Kind == MachineKind.Protocol;

        /// <summary>Height of the name compartment plus the internal activities compartment.</summary>
        public static double HeaderHeight(FsmModel model, Vertex v, Func<string, double> measure = null)
        {
            var h = NameHeight + (v.Stereotype.Length > 0 ? 12 : 0) + (InvariantInside(model, v) ? 12 : 0);
            var n = ActivityRows(model, v, measure).Count;
            if (n > 0) h += n * LineHeight + 6;
            return h;
        }

        /// <summary>
        /// Extents of a state's regions along its region layout, out of <paramref name="total"/>: their own sizes,
        /// the last one taking the rest, or equal parts when some size is missing or they leave nothing for the last one.
        /// </summary>
        public static List<double> RegionSizes(IReadOnlyList<Region> regs, double total)
        {
            var own = regs.Take(regs.Count - 1).Select(r => r.Size).ToList();
            var sum = own.Sum(s => s ?? 0);
            if (own.All(s => s.HasValue && s.Value > 0) && sum < total) return own.Select(s => s.Value).Concat(new[] { total - sum }).ToList();
            return regs.Select(_ => total / regs.Count).ToList();
        }

        public static List<RegionRect> RegionRects(FsmModel model, Vertex v, Func<string, double> measure = null)
        {
            var regs = v.Regions;
            var output = new List<RegionRect>();
            if (regs.Count == 0) return output;
            var top = v.Y + Math.Min(HeaderHeight(model, v, measure), v.H - 20);
            var bh = v.Y + v.H - top;
            var horizontal = v.RegionLayout == RegionLayout.Horizontal;
            var sizes = RegionSizes(regs, horizontal ? v.W : bh);
            var at = horizontal ? v.X : top;
            for (int i = 0; i < regs.Count; i++)
            {
                var rect = horizontal ? new RectD(at, top, sizes[i], bh) : new RectD(v.X, at, v.W, sizes[i]);
                at += sizes[i];
                output.Add(new RegionRect { Id = regs[i].Id, Name = regs[i].Name, Rect = rect });
            }
            return output;
        }

        /// <summary>Deepest region that holds the whole box <paramref name="b"/>, ignoring the states in <paramref name="exclude"/>.</summary>
        public static RegionRect RegionHolding(ModelIndex ix, RectD b, ISet<string> exclude)
        {
            var states = ix.Model.Vertices
                .Where(v => v.Type == VertexType.State && v.Regions.Count > 0 && !exclude.Contains(v.Id))
                .OrderByDescending(ix.Depth);
            foreach (var s in states)
            {
                foreach (var r in RegionRects(ix.Model, s))
                {
                    var q = r.Rect;
                    if (b.X >= q.X - 1e-6 && b.Y >= q.Y - 1e-6 && b.Right <= q.Right + 1e-6 && b.Bottom <= q.Bottom + 1e-6) return r;
                }
            }
            return null;
        }

        /// <summary>Whether region <paramref name="id"/> is region <paramref name="outer"/> or lies inside it, at any depth.</summary>
        public static bool RegionWithin(ModelIndex ix, string id, string outer)
        {
            if (id == outer) return true;
            // Each state once: a region id used twice (a file edited by hand) can make a state its own ancestor.
            var seen = new HashSet<Vertex>();
            for (var o = ix.RegionOwner.TryGetValue(id ?? "", out var s) ? s : null; o != null && seen.Add(o); o = ix.RegionOwner.TryGetValue(o.Parent ?? "", out var p) ? p : null)
            {
                if (o.Parent == outer) return true;
            }
            return false;
        }

        /// <summary>Deepest region under <paramref name="p"/>, ignoring the states in <paramref name="exclude"/>.</summary>
        public static RegionRect RegionAt(ModelIndex ix, PointD p, ISet<string> exclude)
        {
            var states = ix.Model.Vertices
                .Where(v => v.Type == VertexType.State && v.Regions.Count > 0 && !exclude.Contains(v.Id))
                .OrderByDescending(ix.Depth);
            foreach (var s in states)
            {
                foreach (var r in RegionRects(ix.Model, s))
                {
                    if (r.Rect.Contains(p)) return r;
                }
            }
            return null;
        }

        /// <summary>Deepest state under <paramref name="p"/> (with a small margin around its border).</summary>
        public static Vertex StateAt(ModelIndex ix, PointD p, ISet<string> exclude) =>
            ix.Model.Vertices
                .Where(v => v.Type == VertexType.State && !exclude.Contains(v.Id) && new RectD(v.X - 6, v.Y - 6, v.W + 12, v.H + 12).Contains(p))
                .OrderByDescending(ix.Depth)
                .FirstOrDefault();

        /// <summary>Nearest point on the border of <paramref name="s"/>.</summary>
        public static PointD BorderPoint(Vertex s, PointD p)
        {
            var x = Clamp(p.X, s.X, s.X + s.W);
            var y = Clamp(p.Y, s.Y, s.Y + s.H);
            var d0 = Math.Abs(x - s.X);
            var d1 = Math.Abs(s.X + s.W - x);
            var d2 = Math.Abs(y - s.Y);
            var d3 = Math.Abs(s.Y + s.H - y);
            var m = Math.Min(Math.Min(d0, d1), Math.Min(d2, d3));
            if (m == d0) return new PointD(s.X, y);
            if (m == d1) return new PointD(s.X + s.W, y);
            if (m == d2) return new PointD(x, s.Y);
            return new PointD(x, s.Y + s.H);
        }

        /// <summary>Centers the connection point <paramref name="cp"/> on the border of <paramref name="s"/>, nearest to <paramref name="p"/>.</summary>
        public static void SnapToBorder(Vertex cp, Vertex s, PointD p)
        {
            var b = BorderPoint(s, p);
            cp.X = b.X - cp.W / 2;
            cp.Y = b.Y - cp.H / 2;
        }

        private enum ShapeKind { Rect, Diamond, Circle }

        private static ShapeKind KindOf(Vertex v)
        {
            switch (v.Type)
            {
                case VertexType.State:
                case VertexType.Comment:
                case VertexType.Fork:
                case VertexType.Join:
                    return ShapeKind.Rect;
                case VertexType.Choice:
                    return ShapeKind.Diamond;
                default:
                    return ShapeKind.Circle;
            }
        }

        /// <summary>Point where the ray from the center of <paramref name="v"/> towards <paramref name="p"/> leaves its outline.</summary>
        public static PointD Clip(Vertex v, PointD p)
        {
            var c = v.Center;
            var dx = p.X - c.X;
            var dy = p.Y - c.Y;
            if (dx == 0 && dy == 0) return c;
            switch (KindOf(v))
            {
                case ShapeKind.Circle:
                {
                    var d = Math.Sqrt(dx * dx + dy * dy);
                    var r = Math.Min(v.W, v.H) / 2;
                    return new PointD(c.X + dx / d * r, c.Y + dy / d * r);
                }
                case ShapeKind.Diamond:
                {
                    var t = 1 / (Math.Abs(dx) / (v.W / 2) + Math.Abs(dy) / (v.H / 2));
                    return new PointD(c.X + dx * t, c.Y + dy * t);
                }
                default:
                {
                    var tx = dx != 0 ? v.W / 2 / Math.Abs(dx) : double.PositiveInfinity;
                    var ty = dy != 0 ? v.H / 2 / Math.Abs(dy) : double.PositiveInfinity;
                    var t = Math.Min(tx, ty);
                    return new PointD(c.X + dx * t, c.Y + dy * t);
                }
            }
        }

        /// <summary>
        /// An external or local self-transition of a state: a loop with three right angles over one of its corners, but a
        /// composite state's local one, drawn inside it (<see cref="InsideRoute"/>).
        /// </summary>
        public static bool IsLoop(ModelIndex ix, Transition t)
        {
            if (t.Source != t.Target || t.Kind == TransitionKind.Internal) return false;
            var s = ix.Vertex(t.Source);
            return s != null && s.Type == VertexType.State && !(t.Kind == TransitionKind.Local && s.Regions.Count > 0);
        }

        /// <summary>
        /// A transition drawn inside a state along its border, as UML's figure of local transitions draws them (14.2.4.9):
        /// a composite state's local transition to itself, from one of its entry points to the state itself, or a local
        /// one from the state to one of its exit points; null for other transitions. Its bend points are its corners;
        /// without any, it goes in from the border (or the point), along it, and back out: along the bottom edge for the
        /// state to itself, towards the middle of the point's edge for a point.
        /// </summary>
        public static List<PointD> InsideRoute(ModelIndex ix, Transition t, Vertex s, Vertex g)
        {
            var local = t.Kind == TransitionKind.Local;
            var selfLocal = s == g && local && s.Type == VertexType.State && s.Regions.Count > 0;
            var fromPoint = s.Type == VertexType.EntryPoint && ix.IsBorderVertex(s) && s.Parent == g.Id;
            var toPoint = local && g.Type == VertexType.ExitPoint && ix.IsBorderVertex(g) && g.Parent == s.Id;
            if (!selfLocal && !fromPoint && !toPoint) return null;
            var st = fromPoint ? g : s;
            var pts = t.Points;
            if (pts.Count > 0)
            {
                var start = fromPoint ? Clip(s, pts[0]) : BorderPoint(st, pts[0]);
                var end = toPoint ? Clip(g, pts[pts.Count - 1]) : BorderPoint(st, pts[pts.Count - 1]);
                var route = new List<PointD> { start };
                route.AddRange(pts);
                route.Add(end);
                return route;
            }
            var depth = Math.Min(24, Math.Min(st.H / 3, st.W / 3));
            var p = fromPoint ? s : toPoint ? g : null;
            if (p == null)
            {
                var y = st.Y + st.H;
                var a = st.X + st.W * 0.3;
                var b = st.X + st.W * 0.55;
                return new List<PointD> { new PointD(a, y), new PointD(a, y - depth), new PointD(b, y - depth), new PointD(b, y) };
            }
            // The point's edge, the way into the state from it, and the way along it, towards the edge's middle.
            var on = BorderPoint(st, p.Center);
            var vertical = on.X == st.X || on.X == st.X + st.W;
            var nx = vertical ? (on.X == st.X ? 1 : -1) : 0;
            var ny = vertical ? 0 : (on.Y == st.Y ? 1 : -1);
            var middle = st.Center;
            var length = Math.Min(48, (vertical ? st.H : st.W) / 3);
            var ux = vertical ? 0 : (middle.X >= on.X ? length : -length);
            var uy = vertical ? (middle.Y >= on.Y ? length : -length) : 0;
            var inner = new PointD(on.X + nx * depth, on.Y + ny * depth);
            var along = new PointD(inner.X + ux, inner.Y + uy);
            var back = new PointD(on.X + ux, on.Y + uy);
            return fromPoint
                ? new List<PointD> { Clip(p, inner), inner, along, back }
                : new List<PointD> { back, along, inner, Clip(p, inner) };
        }

        /// <summary>Smallest distance between a state and the far corner of its self-transition loop, and between its ends and that corner of the state.</summary>
        public const double LoopMinGap = 10;

        /// <summary>
        /// A state's self-transition loop: the state's corner it goes over (<see cref="Right"/>, <see cref="Below"/>),
        /// its far corner (<see cref="Cx"/>, <see cref="Cy"/>), and where it meets the state's top or bottom edge
        /// (<see cref="Hx"/>) and its side (<see cref="Vy"/>).
        /// </summary>
        public struct LoopFrame
        {
            public bool Right, Below;
            public double Cx, Cy, Hx, Vy;

            /// <summary>Whether the loop starts on the state's top or bottom edge: clockwise over its top-right or bottom-left corner.</summary>
            public bool StartsOnTopOrBottom => Right != Below;

            /// <summary>The loop's three corners, in the order it is drawn.</summary>
            public List<PointD> Corners()
            {
                var h = new PointD(Hx, Cy);
                var far = new PointD(Cx, Cy);
                var v = new PointD(Cx, Vy);
                return StartsOnTopOrBottom ? new List<PointD> { h, far, v } : new List<PointD> { v, far, h };
            }
        }

        /// <summary>
        /// The loop of a state's self-transition. Its bend points are its three corners, or only its far corner,
        /// or none for the default loop over the top-right corner. The far corner's quadrant around the state's
        /// center picks the state's corner.
        /// </summary>
        public static LoopFrame Loop(Transition t, Vertex s)
        {
            var pts = t.Points;
            var gap = Math.Max(18, Math.Min(30, s.W / 3));
            var far = pts.Count == 1 || pts.Count == 3 ? pts[(pts.Count - 1) / 2] : new PointD(s.X + s.W + gap, s.Y - gap);
            var f = new LoopFrame
            {
                Right = far.X >= s.X + s.W / 2,
                Below = far.Y > s.Y + s.H / 2,
                Cx = far.X,
                Cy = far.Y,
            };
            f.Hx = f.Right ? s.X + s.W * 0.72 : s.X + s.W * 0.28;
            f.Vy = f.Below ? s.Y + s.H - Math.Min(s.H * 0.3, 22) : s.Y + Math.Min(s.H * 0.3, 22);
            if (pts.Count == 3)
            {
                f.Hx = (f.StartsOnTopOrBottom ? pts[0] : pts[2]).X;
                f.Vy = (f.StartsOnTopOrBottom ? pts[2] : pts[0]).Y;
            }
            return ClampLoop(f, s);
        }

        /// <summary>Keeps a loop's far corner outside the state, and its ends on the state's edges away from the corner it goes over.</summary>
        public static LoopFrame ClampLoop(LoopFrame f, Vertex s) => new LoopFrame
        {
            Right = f.Right,
            Below = f.Below,
            Cx = f.Right ? Math.Max(f.Cx, s.X + s.W + LoopMinGap) : Math.Min(f.Cx, s.X - LoopMinGap),
            Cy = f.Below ? Math.Max(f.Cy, s.Y + s.H + LoopMinGap) : Math.Min(f.Cy, s.Y - LoopMinGap),
            Hx = f.Right ? Clamp(f.Hx, s.X, s.X + s.W - LoopMinGap) : Clamp(f.Hx, s.X + LoopMinGap, s.X + s.W),
            Vy = f.Below ? Clamp(f.Vy, s.Y, s.Y + s.H - LoopMinGap) : Clamp(f.Vy, s.Y + LoopMinGap, s.Y + s.H),
        };

        /// <summary>Points of a state's self-transition loop, clockwise around the state's corner.</summary>
        public static List<PointD> LoopRoute(Transition t, Vertex s)
        {
            var f = Loop(t, s);
            var onTopOrBottom = new PointD(f.Hx, f.Below ? s.Y + s.H : s.Y);
            var onSide = new PointD(f.Right ? s.X + s.W : s.X, f.Vy);
            var output = new List<PointD> { f.StartsOnTopOrBottom ? onTopOrBottom : onSide };
            output.AddRange(f.Corners());
            output.Add(f.StartsOnTopOrBottom ? onSide : onTopOrBottom);
            return output;
        }

        /// <summary>The polyline a transition is drawn along, or null when an end is missing.</summary>
        public static List<PointD> Route(ModelIndex ix, Transition t)
        {
            var s = ix.Vertex(t.Source);
            var g = ix.Vertex(t.Target);
            if (s != null && g == null && t.Kind != TransitionKind.Internal)
            {
                // A transition whose target doesn't exist (a reference that names nothing): a short arrow ending in a marker.
                var bends = new List<PointD>(t.Points);
                var tip = bends.Count > 0 ? bends[bends.Count - 1] : new PointD(s.X + s.W + 46, s.Y + s.H / 2);
                if (bends.Count > 0) bends.RemoveAt(bends.Count - 1);
                var route = new List<PointD> { Clip(s, bends.Count > 0 ? bends[0] : tip) };
                route.AddRange(bends);
                route.Add(tip);
                return route;
            }
            if (s == null || g == null) return null;
            var inside = InsideRoute(ix, t, s, g);
            if (inside != null) return inside;
            if (IsLoop(ix, t)) return LoopRoute(t, s);
            var pts = t.Points;
            if (s == g && pts.Count == 0)
            {
                // Other self transitions: a loop over the top-right corner.
                var gap = Math.Max(18, Math.Min(30, s.W / 3));
                var a = new PointD(s.X + s.W * 0.72, s.Y - gap);
                var b = new PointD(s.X + s.W + gap, s.Y - gap);
                var c = new PointD(s.X + s.W + gap, s.Y + Math.Min(s.H * 0.3, 22));
                var start0 = s.Type == VertexType.State ? new PointD(a.X, s.Y) : Clip(s, a);
                var end0 = s.Type == VertexType.State ? new PointD(s.X + s.W, c.Y) : Clip(s, c);
                return new List<PointD> { start0, a, b, c, end0 };
            }
            PointD start, end;
            var first = pts.Count > 0 ? pts[0] : (PointD?)null;
            var last = pts.Count > 0 ? pts[pts.Count - 1] : (PointD?)null;
            if (ix.IsInside(g, s.Id))
            {
                start = BorderPoint(s, first ?? g.Center);
                end = Clip(g, last ?? start);
                // UML 14.2.4.9: an external transition leaves its source's border before coming back inside; a local
                // one starts on the border, inside.
                if (t.Kind != TransitionKind.Local)
                {
                    var hook = OutwardHook(s, start, first ?? end);
                    var hooked = new List<PointD> { start };
                    hooked.AddRange(hook);
                    hooked.AddRange(pts);
                    hooked.Add(pts.Count > 0 ? end : Clip(g, hook[1]));
                    return hooked;
                }
            }
            else if (ix.IsInside(s, g.Id))
            {
                end = BorderPoint(g, last ?? s.Center);
                start = Clip(s, first ?? end);
            }
            else
            {
                start = Clip(s, first ?? g.Center);
                end = Clip(g, last ?? s.Center);
            }
            var output = new List<PointD> { start };
            output.AddRange(pts);
            output.Add(end);
            return output;
        }

        /// <summary>How far an external transition into its source's inside goes out of the border, and along it.</summary>
        public const double Hook = 16;

        /// <summary>
        /// The two corners of an external transition from a composite state <paramref name="s"/> to what it contains:
        /// out of the border at <paramref name="start"/>, then along it towards <paramref name="next"/> (the next point
        /// inside), from where it goes back in.
        /// </summary>
        public static PointD[] OutwardHook(Vertex s, PointD start, PointD next)
        {
            var vertical = start.X == s.X || start.X == s.X + s.W;
            var ox = vertical ? (start.X == s.X ? -1 : 1) : 0;
            var oy = vertical ? 0 : (start.Y == s.Y ? -1 : 1);
            var ax = vertical ? 0 : (next.X >= start.X ? 1 : -1);
            var ay = vertical ? (next.Y >= start.Y ? 1 : -1) : 0;
            var a = new PointD(start.X + ox * Hook, start.Y + oy * Hook);
            return new[] { a, new PointD(a.X + ax * Hook, a.Y + ay * Hook) };
        }

        /// <summary>The number of points <see cref="Route"/> adds after its start that aren't bend points of the transition (an outward hook's corners).</summary>
        public static int HookLength(ModelIndex ix, Transition t)
        {
            var s = ix.Vertex(t.Source);
            var g = ix.Vertex(t.Target);
            return s != null && g != null && s != g && t.Kind != TransitionKind.Local && t.Kind != TransitionKind.Internal && ix.IsInside(g, s.Id) ? 2 : 0;
        }

        /// <summary>Point halfway along the polyline, with the direction of the segment it is on.</summary>
        public static (PointD Point, double Dx, double Dy) PolylineMid(IReadOnlyList<PointD> pts)
        {
            double total = 0;
            for (int i = 1; i < pts.Count; i++) total += Dist(pts[i - 1], pts[i]);
            var half = total / 2;
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1];
                var b = pts[i];
                var len = Dist(a, b);
                if (len >= half && len > 0)
                {
                    var k = half / len;
                    return (new PointD(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k), b.X - a.X, b.Y - a.Y);
                }
                half -= len;
            }
            return (pts[0], 1, 0);
        }

        public static double Dist(PointD a, PointD b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

        /// <summary>Label position and alignment: beside the middle of the line, above it or to its left.</summary>
        public static LabelPlacement LabelPos(Transition t, IReadOnlyList<PointD> pts)
        {
            var (m, dx, dy) = PolylineMid(pts);
            var off = t.LabelOffset ?? new PointD(0, 0);
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len == 0) len = 1;
            var nx = -dy / len;
            var ny = dx / len;
            if (ny > 0.2 || (Math.Abs(ny) <= 0.2 && nx > 0))
            {
                nx = -nx;
                ny = -ny;
            }
            var anchor = nx < -0.5 ? TextAnchor.End : nx > 0.5 ? TextAnchor.Start : TextAnchor.Middle;
            return new LabelPlacement
            {
                X = m.X + nx * 6 + off.X,
                Y = m.Y + ny * 6 + off.Y + (ny < -0.5 ? -2 : 4),
                Anchor = anchor,
                Up = ny < -0.5,
            };
        }

        public static double DistToSegment(PointD p, PointD a, PointD b)
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var l2 = dx * dx + dy * dy;
            var t = l2 != 0 ? Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1) : 0;
            return Dist(p, new PointD(a.X + t * dx, a.Y + t * dy));
        }

        /// <summary>
        /// Estimated width of a text in the 11px diagram font, fsm-cli's (<c>estimate_width</c>): 6.6 px a UTF-16 unit,
        /// two for a wide character, none for a mark.
        /// </summary>
        public static double EstimateLabelWidth(string label)
        {
            var units = 0;
            foreach (var c in label) units += IsWide(c) ? 2 : IsMark(c) ? 0 : 1;
            return units * 6.6;
        }

        /// <summary>
        /// A character of no width of its own: a combining accent, a Hebrew or Arabic vowel point, a Devanagari or Thai
        /// vowel or tone mark, a zero-width space or joiner, a direction mark, a variation selector.
        /// </summary>
        static bool IsMark(char c) =>
            (c >= 0x0300 && c <= 0x036F) || (c >= 0x0483 && c <= 0x0489) || (c >= 0x0591 && c <= 0x05BD) || c == 0x05BF ||
            (c >= 0x05C1 && c <= 0x05C2) || (c >= 0x05C4 && c <= 0x05C5) || c == 0x05C7 || (c >= 0x0610 && c <= 0x061A) ||
            (c >= 0x064B && c <= 0x065F) || c == 0x0670 || (c >= 0x06D6 && c <= 0x06DC) || (c >= 0x06DF && c <= 0x06E4) ||
            (c >= 0x06E7 && c <= 0x06E8) || (c >= 0x06EA && c <= 0x06ED) || (c >= 0x0900 && c <= 0x0902) || c == 0x093A || c == 0x093C ||
            (c >= 0x0941 && c <= 0x0948) || c == 0x094D || (c >= 0x0951 && c <= 0x0957) || (c >= 0x0962 && c <= 0x0963) || c == 0x0E31 ||
            (c >= 0x0E34 && c <= 0x0E3A) || (c >= 0x0E47 && c <= 0x0E4E) || (c >= 0x200B && c <= 0x200F) || (c >= 0xFE00 && c <= 0xFE0F);

        /// <summary>A character twice as wide as a Latin letter: Chinese, Japanese and Korean characters, their punctuation, full-width forms.</summary>
        static bool IsWide(char c) =>
            (c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0x303E) || (c >= 0x3041 && c <= 0x33FF) || (c >= 0x3400 && c <= 0x4DBF) ||
            (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0xA000 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0xF900 && c <= 0xFAFF) ||
            (c >= 0xFE30 && c <= 0xFE4F) || (c >= 0xFF00 && c <= 0xFF60) || (c >= 0xFFE0 && c <= 0xFFE6);

        /// <summary>
        /// Splits a comment's text into the lines drawn in its box, wrapping at spaces (or inside words too long
        /// for a line) so that each line is at most <paramref name="width"/> wide as measured by
        /// <paramref name="measure"/> in the 11px diagram font.
        /// </summary>
        public static List<string> CommentLines(string text, double width, Func<string, double> measure = null)
        {
            measure = measure ?? EstimateLabelWidth;
            var lines = new List<string>();
            foreach (var para in text.Split('\n'))
            {
                var line = "";
                // One \r, as replace(/\r$/, '') does in the other editions.
                var p = para.EndsWith("\r", StringComparison.Ordinal) ? para.Substring(0, para.Length - 1) : para;
                foreach (var word in p.Split(' '))
                {
                    var candidate = line.Length > 0 ? line + " " + word : word;
                    if (line.Length == 0 || measure(candidate) <= width)
                    {
                        line = candidate;
                    }
                    else
                    {
                        lines.Add(line);
                        line = word;
                    }
                    while (line.Length > 1 && measure(line) > width)
                    {
                        var k = line.Length - 1;
                        while (k > 1 && measure(line.Substring(0, k)) > width) k--;
                        lines.Add(line.Substring(0, k));
                        line = line.Substring(k);
                    }
                }
                lines.Add(line);
            }
            return lines;
        }

        /// <summary>Bounds of everything drawn, including captions and transition labels.</summary>
        public static RectD ContentBounds(ModelIndex ix, Func<string, double> labelWidth = null)
        {
            var model = ix.Model;
            labelWidth = labelWidth ?? EstimateLabelWidth;
            if (model.Vertices.Count == 0) return new RectD(0, 0, 400, 300);
            double x1 = double.PositiveInfinity, y1 = double.PositiveInfinity, x2 = double.NegativeInfinity, y2 = double.NegativeInfinity;
            void Add(double x, double y)
            {
                x1 = Math.Min(x1, x);
                y1 = Math.Min(y1, y);
                x2 = Math.Max(x2, x);
                y2 = Math.Max(y2, y);
            }
            foreach (var v in model.Vertices)
            {
                Add(v.X, v.Y);
                var caption = (v.Invariant.Length > 0 && !InvariantInside(model, v)) || (Format.Shown(v.Name).Length > 0 && v.Type != VertexType.State);
                Add(v.X + v.W, v.Y + v.H + (caption ? 16 : 0));
            }
            foreach (var t in model.Transitions)
            {
                var pts = Route(ix, t);
                if (pts == null) continue;
                foreach (var p in pts) Add(p.X, p.Y);
                var lines = Labels.TransitionLabelLines(model, t);
                if (lines.Count > 0)
                {
                    var lp = LabelPos(t, pts);
                    var w = lines.Max(labelWidth);
                    var x0 = lp.Anchor == TextAnchor.End ? lp.X - w : lp.Anchor == TextAnchor.Start ? lp.X : lp.X - w / 2;
                    Add(x0, LabelLineY(lp, 0, lines.Count) - 12);
                    Add(x0 + w, LabelLineY(lp, lines.Count - 1, lines.Count) + 4);
                }
            }
            return new RectD(x1, y1, x2 - x1, y2 - y1);
        }

        /// <summary>Vertices in drawing order: outer ones first, border points above their state.</summary>
        public static List<Vertex> DrawingOrder(ModelIndex ix) =>
            ix.Model.Vertices
                .Select((v, i) => (v, i, d: ix.Depth(v) + (ix.IsBorderVertex(v) ? 0.5 : 0)))
                .OrderBy(o => o.d)
                .ThenBy(o => o.i)
                .Select(o => o.v)
                .ToList();

        /// <summary>A transition whose target doesn't exist (a reference that names nothing): drawn as a short arrow ending in a marker.</summary>
        public static bool IsDangling(ModelIndex ix, Transition t) => ix.Vertex(t.Source) != null && ix.Vertex(t.Target) == null && t.Kind != TransitionKind.Internal;

        /// <summary>The color an element is drawn in: its own, or for an initial or history pseudostate its transition's.</summary>
        public static string ColorOf(FsmModel model, Vertex v)
        {
            var pseudo = v.Type == VertexType.Initial || v.Type == VertexType.ShallowHistory || v.Type == VertexType.DeepHistory;
            return ElementColors.Of(pseudo ? model.Transitions.FirstOrDefault(t => t.Source == v.Id)?.Color : v.Color);
        }

        /// <summary>Whether a transition is drawn as a line (internal transitions are listed in the state instead).</summary>
        public static bool IsDrawn(ModelIndex ix, Transition t) =>
            !(t.Kind == TransitionKind.Internal && t.Source == t.Target && ix.Vertex(t.Source)?.Type == VertexType.State);

        /// <summary>Arrow head at <paramref name="b"/> for a line coming from <paramref name="a"/>.</summary>
        public static (PointD P1, PointD P2) ArrowHead(PointD a, PointD b)
        {
            var ang = Math.Atan2(b.Y - a.Y, b.X - a.X);
            const double L = 10;
            const double W = 0.42;
            return (new PointD(b.X - L * Math.Cos(ang - W), b.Y - L * Math.Sin(ang - W)),
                    new PointD(b.X - L * Math.Cos(ang + W), b.Y - L * Math.Sin(ang + W)));
        }

        /// <summary>The area of region <paramref name="id"/>, as a box to draw a comment's anchor to, or null when there is none.</summary>
        private static Vertex RegionArea(ModelIndex ix, string id)
        {
            if (!ix.RegionOwner.TryGetValue(id ?? "", out var owner) || owner == null) return null;
            var r = RegionRects(ix.Model, owner).FirstOrDefault(x => x.Id == id);
            return r == null ? null : new Vertex { Type = VertexType.State, X = r.Rect.X, Y = r.Rect.Y, W = r.Rect.W, H = r.Rect.H };
        }

        /// <summary>The dashed lines linking a comment to the elements it annotates.</summary>
        public static IEnumerable<(PointD From, PointD To)> AnchorLines(ModelIndex ix, Vertex comment)
        {
            foreach (var a in comment.Anchors)
            {
                // The top state is around every comment: no line.
                if (ix.Vertex(a) is Vertex top && top.IsTop) continue;
                // An internal transition drawn in its state's compartment: the line goes to the state; a region: to its area.
                var target = ix.Vertex(a) ?? RegionArea(ix, a) ?? (ix.Transition(a) is Transition it && it.Kind == TransitionKind.Internal && it.Source == it.Target
                    && ix.Vertex(it.Source) is Vertex s && s.Type == VertexType.State ? s : null);
                PointD? p = null;
                if (target != null)
                {
                    p = target.Center;
                }
                else if (ix.Transition(a) is Transition t)
                {
                    var pts = Route(ix, t);
                    if (pts != null) p = PolylineMid(pts).Point;
                }
                if (p == null) continue;
                var from = Clip(comment, p.Value);
                var to = target != null ? Clip(target, from) : p.Value;
                yield return (from, to);
            }
        }
    }
}
