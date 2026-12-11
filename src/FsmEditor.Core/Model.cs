using System;
using System.Collections.Generic;
using System.Linq;

namespace FsmEditor.Core
{
    /// <summary>
    /// In-memory UML state machine model. Files store it as JSON, the model and its
    /// layout in two files (see <see cref="Format"/>; files of earlier versions are XMI,
    /// see <see cref="Xmi"/>); the diagram editor works on this form, with absolute
    /// coordinates. Ids are derived from the names when a file is read; the editor makes
    /// its own for the elements it creates.
    ///
    /// The hierarchy is flat: every vertex points to its owner through
    /// <see cref="Vertex.Parent"/>, which is either the id of a region of a
    /// composite state or, for connection points, the id of the owning state.
    ///
    /// One vertex has no parent (<c>""</c>): the machine's top state
    /// (<see cref="FsmModel.Top"/>), a composite state that holds everything else.
    /// Its name is the machine's, and its entry and exit points are the machine's;
    /// a submachine state that references this machine exposes them through
    /// <see cref="VertexType.ConnectionPointRef"/> vertices placed on its border.
    /// </summary>
    public enum VertexType
    {
        State,
        Final,
        Initial,
        ShallowHistory,
        DeepHistory,
        Choice,
        Junction,
        Fork,
        Join,
        EntryPoint,
        ExitPoint,
        Terminate,
        ConnectionPointRef,
        Comment,
    }

    public enum PointKind { Entry, Exit }

    public enum TransitionKind { External, Internal, Local }

    public enum MachineKind { Behavioral, Protocol }

    public enum RegionLayout { Vertical, Horizontal }

    public struct PointD : IEquatable<PointD>
    {
        public double X;
        public double Y;

        public PointD(double x, double y)
        {
            X = x;
            Y = y;
        }

        public bool Equals(PointD other) => X == other.X && Y == other.Y;
        public override bool Equals(object obj) => obj is PointD p && Equals(p);
        public override int GetHashCode() => X.GetHashCode() * 31 + Y.GetHashCode();
        public override string ToString() => $"{X},{Y}";
    }

    /// <summary>
    /// Diagram colors (<c>#rrggbb</c>): an element's own <c>Color</c>, and per item
    /// in <c>ItemColors</c>, keyed by <see cref="ItemKeys"/>.
    /// </summary>
    public static class ElementColors
    {
        /// <summary>
        /// Items of a state or transition that can have their own color, in file order:
        /// <c>background</c> is the fill of a composite state's regions (its own color tints
        /// only the header then), the others are items of the text.
        /// </summary>
        public static readonly string[] ItemKeys =
        {
            "background", "entry", "exit", "doActivity", "deferrable", "invariant",
            "triggers", "guard", "action", "precondition", "postcondition",
        };

        /// <summary>Colors offered by the properties panel, readable on light and dark backgrounds.</summary>
        public static readonly string[] Palette =
        {
            "#e5484d", "#f76b15", "#d4a20b", "#30a46c", "#12a594", "#0090ff",
            "#3e63dd", "#8e4ec6", "#d6409f", "#a18072", "#8b8d98", "#5b5bd6",
        };

        public static bool IsColor(string s) =>
            s != null && s.Length == 7 && s[0] == '#' && s.Skip(1).All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

        /// <summary>The color of one item: its own, else the element's, else null.</summary>
        public static string Item(string own, IDictionary<string, string> items, string key) =>
            items.TryGetValue(key, out var c) && IsColor(c) ? c : IsColor(own) ? own : null;

        /// <summary>The element's own color, or null.</summary>
        public static string Of(string own) => IsColor(own) ? own : null;

        /// <summary>The background color of a composite state's regions, or null (it doesn't fall back to the state's own color).</summary>
        public static string Background(IDictionary<string, string> items) =>
            items.TryGetValue("background", out var c) && IsColor(c) ? c : null;

        /// <summary>Red, green and blue of a <c>#rrggbb</c> color.</summary>
        public static (int R, int G, int B) Rgb(string c) =>
            (Convert.ToInt32(c.Substring(1, 2), 16), Convert.ToInt32(c.Substring(3, 2), 16), Convert.ToInt32(c.Substring(5, 2), 16));

        /// <summary>Share of a shape's color in the tint of its fill.</summary>
        public const double TintAmount = 0.16;

        /// <summary>Fill of a colored shape in the SVG export: a light tint of its color over the shape background (#fdfdfd).</summary>
        public static string Tint(string c)
        {
            var (r, g, b) = Rgb(c);
            string Mix(int v) => ((int)Num.Round(v * TintAmount + 0xfd * 0.84)).ToString("x2");
            return "#" + Mix(r) + Mix(g) + Mix(b);
        }
    }

    public sealed class Region
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>
        /// Regions of a state: extent along the state's region layout (height when stacked, width side by
        /// side). The last region takes whatever the others leave; without sizes, the regions share the
        /// state equally.
        /// </summary>
        public double? Size { get; set; }

        public Region Clone() => new Region { Id = Id, Name = Name, Size = Size };
    }

    public sealed class Vertex
    {
        public string Id { get; set; } = "";
        public VertexType Type { get; set; }
        public string Name { get; set; } = "";
        public string Parent { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }

        // state
        public List<Region> Regions { get; set; } = new List<Region>();
        /// <summary>How the regions of an orthogonal state are arranged; null when never set (stacked).</summary>
        public RegionLayout? RegionLayout { get; set; }
        public string Entry { get; set; } = "";
        public string Exit { get; set; } = "";
        public string DoActivity { get; set; } = "";
        public List<string> Deferrable { get; set; } = new List<string>();
        public string Invariant { get; set; } = "";
        /// <summary>Submachine state: path of the referenced state machine's file, relative to this one, e.g. <c>Payment.fsm</c>.</summary>
        public string Submachine { get; set; } = "";
        public string Stereotype { get; set; } = "";

        // connectionPointRef: name of the entry/exit point in the submachine's file
        public string Ref { get; set; } = "";
        public PointKind PointKind { get; set; }

        // comment
        public string Text { get; set; } = "";
        /// <summary>Ids of the annotated vertices and transitions (references that name nothing: see <see cref="Format"/>).</summary>
        public List<string> Anchors { get; set; } = new List<string>();

        /// <summary>Diagram color, <c>#rrggbb</c>, or empty for the default (see <see cref="ElementColors"/>).</summary>
        public string Color { get; set; } = "";
        /// <summary>Colors of items of the state's text, keyed by <see cref="ElementColors.ItemKeys"/>.</summary>
        public Dictionary<string, string> ItemColors { get; set; } = new Dictionary<string, string>();
        /// <summary>
        /// Id of the group the vertex belongs to, or empty, for the diagram: its members move together. Groups are flat,
        /// their members share one region, and vertices on a state's border are never grouped (see <see cref="FsmModel.NormalizeGroups"/>).
        /// </summary>
        public string Group { get; set; } = "";

        /// <summary>Is it the machine's top state?</summary>
        public bool IsTop => string.IsNullOrEmpty(Parent);

        public double CenterX => X + W / 2;
        public double CenterY => Y + H / 2;
        public PointD Center => new PointD(X + W / 2, Y + H / 2);

        public Vertex Clone()
        {
            var v = (Vertex)MemberwiseClone();
            v.Regions = Regions.Select(r => r.Clone()).ToList();
            v.Deferrable = new List<string>(Deferrable);
            v.Anchors = new List<string>(Anchors);
            v.ItemColors = new Dictionary<string, string>(ItemColors);
            return v;
        }
    }

    public sealed class Transition
    {
        public string Id { get; set; } = "";
        public string Source { get; set; } = "";
        /// <summary>Id of the target vertex, or a reference that names nothing (see <see cref="Format.Unresolved"/>).</summary>
        public string Target { get; set; } = "";
        public TransitionKind Kind { get; set; }
        public List<string> Triggers { get; set; } = new List<string>();
        public string Guard { get; set; } = "";
        public string Action { get; set; } = "";
        /// <summary>Protocol state machines only.</summary>
        public string Precondition { get; set; } = "";
        public string Postcondition { get; set; } = "";
        /// <summary>Bend points; empty for a straight line.</summary>
        public List<PointD> Points { get; set; } = new List<PointD>();
        /// <summary>Offset of the label from its default place, or null when it was never moved.</summary>
        public PointD? LabelOffset { get; set; }
        /// <summary>Diagram color, <c>#rrggbb</c>, or empty for the default (see <see cref="ElementColors"/>).</summary>
        public string Color { get; set; } = "";
        /// <summary>Colors of the label's items, keyed by <see cref="ElementColors.ItemKeys"/>.</summary>
        public Dictionary<string, string> ItemColors { get; set; } = new Dictionary<string, string>();

        public Transition Clone()
        {
            var t = (Transition)MemberwiseClone();
            t.Triggers = new List<string>(Triggers);
            t.Points = new List<PointD>(Points);
            t.ItemColors = new Dictionary<string, string>(ItemColors);
            return t;
        }
    }

    public sealed class FsmModel
    {
        public MachineKind Kind { get; set; }
        /// <summary>The name of the classifier the machine belongs to.</summary>
        public string Context { get; set; } = "";
        public string Documentation { get; set; } = "";
        /// <summary>The machine's top state among them (<see cref="Top"/>).</summary>
        public List<Vertex> Vertices { get; set; } = new List<Vertex>();
        public List<Transition> Transitions { get; set; } = new List<Transition>();

        /// <summary>The machine's top state: the vertex without a parent.</summary>
        public Vertex Top => Vertices.First(v => v.IsTop);

        /// <summary>The machine's name: its top state's.</summary>
        public string Name
        {
            get => Top.Name;
            set => Top.Name = value;
        }

        public FsmModel Clone()
        {
            var m = (FsmModel)MemberwiseClone();
            m.Vertices = Vertices.Select(v => v.Clone()).ToList();
            m.Transitions = Transitions.Select(t => t.Clone()).ToList();
            return m;
        }

        public static FsmModel CreateDefault(string name = "StateMachine", MachineKind kind = MachineKind.Behavioral) => new FsmModel
        {
            Kind = kind,
            Vertices =
            {
                new Vertex { Id = "top", Type = VertexType.State, Name = name, X = 0, Y = 0, W = 600, H = 360, Regions = { new Region { Id = "r_root" } } },
                new Vertex { Id = "v_init", Type = VertexType.Initial, Parent = "r_root", X = 60, Y = 100, W = 20, H = 20 },
                new Vertex { Id = "v_idle", Type = VertexType.State, Name = name == "Idle" ? "Idle1" : "Idle", Parent = "r_root", X = 160, Y = 80, W = 140, H = 60 },
            },
            Transitions = { new Transition { Id = "t_init", Source = "v_init", Target = "v_idle" } },
        };

        /// <summary>Fills in defaults so partially specified models are safe to use.</summary>
        public FsmModel Normalize()
        {
            Context = Context ?? "";
            Documentation = Documentation ?? "";
            Vertices = Vertices ?? new List<Vertex>();
            Transitions = Transitions ?? new List<Transition>();
            foreach (var v in Vertices)
            {
                v.Name = v.Name ?? "";
                v.Parent = v.Parent ?? "";
                v.Regions = v.Regions ?? new List<Region>();
                v.Deferrable = v.Deferrable ?? new List<string>();
                v.Anchors = v.Anchors ?? new List<string>();
                v.Entry = v.Entry ?? "";
                v.Exit = v.Exit ?? "";
                v.DoActivity = v.DoActivity ?? "";
                v.Invariant = v.Invariant ?? "";
                v.Submachine = v.Submachine ?? "";
                v.Stereotype = v.Stereotype ?? "";
                v.Ref = v.Ref ?? "";
                v.Text = v.Text ?? "";
                v.Group = v.Group ?? "";
            }
            NormalizeGroups();
            var types = new Dictionary<string, VertexType>();
            var composite = new HashSet<string>();
            foreach (var v in Vertices)
            {
                if (v.Id != null) types[v.Id] = v.Type;
                if (v.Id != null && v.Regions != null && v.Regions.Count > 0) composite.Add(v.Id);
            }
            foreach (var t in Transitions)
            {
                t.Triggers = t.Triggers ?? new List<string>();
                t.Points = t.Points ?? new List<PointD>();
                t.Guard = t.Guard ?? "";
                t.Action = t.Action ?? "";
                t.Precondition = t.Precondition ?? "";
                t.Postcondition = t.Postcondition ?? "";
                // A state's self-transition is a loop whose bend points are its three corners, or only its
                // far corner: other numbers of free bend points, from older versions, go back to the default loop.
                // A composite state's local one is drawn inside it, along its border, with any bend points.
                var inside = t.Kind == TransitionKind.Local && t.Source != null && composite.Contains(t.Source);
                if (t.Source == t.Target && t.Kind != TransitionKind.Internal && t.Source != null && !inside
                    && types.TryGetValue(t.Source, out var type) && type == VertexType.State && (t.Points.Count == 2 || t.Points.Count > 3))
                {
                    t.Points.Clear();
                    t.LabelOffset = null;
                }
            }
            return this;
        }

        /// <summary>
        /// Keeps the groups the diagram can show. A group is the vertices sharing a <see cref="Vertex.Group"/> id: those on
        /// a state's border, and the top state, leave it, and so do those outside the region of its first member (in file order). A group left
        /// with fewer than two members is dissolved.
        /// </summary>
        public void NormalizeGroups()
        {
            var ids = new HashSet<string>(Vertices.Select(v => v.Id));
            var parents = new Dictionary<string, string>();
            var counts = new Dictionary<string, int>();
            foreach (var v in Vertices)
            {
                var border = v.Type == VertexType.ConnectionPointRef
                    || ((v.Type == VertexType.EntryPoint || v.Type == VertexType.ExitPoint) && ids.Contains(v.Parent));
                if (string.IsNullOrEmpty(v.Group) || v.IsTop || border)
                {
                    v.Group = "";
                    continue;
                }
                if (!parents.TryGetValue(v.Group, out var parent)) parents[v.Group] = v.Parent;
                else if (parent != v.Parent)
                {
                    v.Group = "";
                    continue;
                }
                counts[v.Group] = counts.TryGetValue(v.Group, out var n) ? n + 1 : 1;
            }
            foreach (var v in Vertices)
            {
                if (v.Group.Length > 0 && counts[v.Group] < 2) v.Group = "";
            }
        }

        /// <summary>Whether the machine can be started by default: an initial pseudostate in every region of its top state that holds states.</summary>
        public bool HasDefaultEntry() => Top.Regions.All(r =>
            Vertices.Any(v => v.Parent == r.Id && v.Type == VertexType.Initial)
            || !Vertices.Any(v => v.Parent == r.Id && (v.Type == VertexType.State || v.Type == VertexType.Final)));

        /// <summary>The machine's own entry and exit points, its top state's, by name: the machines using it refer to them by name.</summary>
        public List<ConnectionPointInfo> MachineConnectionPoints()
        {
            var top = Top.Id;
            return Vertices
                .Where(v => (v.Type == VertexType.EntryPoint || v.Type == VertexType.ExitPoint) && v.Parent == top)
                .Select(v => new ConnectionPointInfo(v.Name, v.Name, v.Type == VertexType.EntryPoint ? PointKind.Entry : PointKind.Exit))
                .ToList();
        }
    }

    public static class VertexTypes
    {
        public static bool IsPseudostate(this VertexType t) =>
            t == VertexType.Initial || t == VertexType.ShallowHistory || t == VertexType.DeepHistory ||
            t == VertexType.Choice || t == VertexType.Junction || t == VertexType.Fork || t == VertexType.Join ||
            t == VertexType.EntryPoint || t == VertexType.ExitPoint || t == VertexType.Terminate;

        public static bool IsPointType(this VertexType t) =>
            t == VertexType.EntryPoint || t == VertexType.ExitPoint || t == VertexType.ConnectionPointRef;

        /// <summary>The name used in files and messages: <c>shallowHistory</c>, <c>connectionPointRef</c>…</summary>
        public static string Key(this VertexType t)
        {
            var s = t.ToString();
            return char.ToLowerInvariant(s[0]) + s.Substring(1);
        }

        public static bool TryParseKey(string key, out VertexType type)
        {
            foreach (VertexType t in Enum.GetValues(typeof(VertexType)))
            {
                if (t.Key() == key)
                {
                    type = t;
                    return true;
                }
            }
            type = VertexType.Initial;
            return false;
        }

        /// <summary>Lowercase label used in validation messages.</summary>
        public static string Label(this VertexType t)
        {
            switch (t)
            {
                case VertexType.State: return "state";
                case VertexType.Final: return "final state";
                case VertexType.Initial: return "initial pseudostate";
                case VertexType.ShallowHistory: return "shallow history";
                case VertexType.DeepHistory: return "deep history";
                case VertexType.Choice: return "choice";
                case VertexType.Junction: return "junction";
                case VertexType.Fork: return "fork";
                case VertexType.Join: return "join";
                case VertexType.EntryPoint: return "entry point";
                case VertexType.ExitPoint: return "exit point";
                case VertexType.ConnectionPointRef: return "connection point reference";
                case VertexType.Terminate: return "terminate";
                default: return "comment";
            }
        }

        /// <summary>Title-case label used in the editor.</summary>
        public static string Title(this VertexType t)
        {
            switch (t)
            {
                case VertexType.State: return "State";
                case VertexType.Final: return "Final State";
                case VertexType.Initial: return "Initial";
                case VertexType.ShallowHistory: return "Shallow History";
                case VertexType.DeepHistory: return "Deep History";
                case VertexType.Choice: return "Choice";
                case VertexType.Junction: return "Junction";
                case VertexType.Fork: return "Fork";
                case VertexType.Join: return "Join";
                case VertexType.EntryPoint: return "Entry Point";
                case VertexType.ExitPoint: return "Exit Point";
                case VertexType.Terminate: return "Terminate";
                case VertexType.ConnectionPointRef: return "Connection Point Reference";
                default: return "Comment";
            }
        }

        /// <summary>Default size of a new or unplaced vertex.</summary>
        public static (double W, double H) DefaultSize(this VertexType t)
        {
            switch (t)
            {
                case VertexType.State: return (140, 60);
                case VertexType.Final: return (26, 26);
                case VertexType.Initial: return (20, 20);
                case VertexType.ShallowHistory:
                case VertexType.DeepHistory: return (26, 26);
                case VertexType.Choice: return (28, 28);
                case VertexType.Junction: return (14, 14);
                case VertexType.Fork:
                case VertexType.Join: return (90, 8);
                case VertexType.EntryPoint:
                case VertexType.ExitPoint:
                case VertexType.ConnectionPointRef: return (16, 16);
                case VertexType.Terminate: return (20, 20);
                case VertexType.Comment: return (160, 64);
                default: return (40, 40);
            }
        }
    }

    public sealed class ConnectionPointInfo
    {
        public ConnectionPointInfo(string id, string name, PointKind kind)
        {
            Id = id;
            Name = name;
            Kind = kind;
        }

        public string Id { get; }
        public string Name { get; }
        public PointKind Kind { get; }
    }

    /// <summary>A state machine found in the workspace that submachine states can reference.</summary>
    public sealed class MachineInfo
    {
        /// <summary>Path relative to the referencing file, e.g. <c>Payment.fsm</c>.</summary>
        public string Href { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>Path shown to the user (relative to the solution when possible).</summary>
        public string File { get; set; } = "";
        public List<ConnectionPointInfo> Points { get; set; } = new List<ConnectionPointInfo>();
        /// <summary>It can be started by default (<see cref="FsmModel.HasDefaultEntry"/>).</summary>
        public bool DefaultEntry { get; set; } = true;
        /// <summary>The file, as the workspace listed it.</summary>
        public string Path { get; set; } = "";
    }

    /// <summary>What is known about a machine referenced by submachine states.</summary>
    public sealed class SubmachineInfo
    {
        public bool Found { get; set; }
        public string Name { get; set; } = "";
        public string File { get; set; } = "";
        public List<ConnectionPointInfo> Points { get; set; } = new List<ConnectionPointInfo>();
        /// <summary>It can be started by default (<see cref="FsmModel.HasDefaultEntry"/>).</summary>
        public bool DefaultEntry { get; set; } = true;
        /// <summary>What entering it leads to at once, seeing into its own submachines (<see cref="Validation.AtOnceOf"/>).</summary>
        public MachineAtOnce AtOnce { get; set; } = new MachineAtOnce();
        /// <summary>It leads back, directly or through other machines, to the machine being validated: it would contain itself.</summary>
        public bool Recursive { get; set; }
    }

    /// <summary>What entering a machine leads to at once, through completion transitions alone, without waiting for an event.</summary>
    public sealed class AtOnce
    {
        /// <summary>It may finish: every region of its top state reaches a final state.</summary>
        public bool Finishes { get; set; }
        /// <summary>The names of its exit points it may leave through.</summary>
        public List<string> Exits { get; set; } = new List<string>();
    }

    /// <summary><see cref="AtOnce"/> for a machine entered by default, and through each of its entry points (by name).</summary>
    public sealed class MachineAtOnce
    {
        public AtOnce Default { get; set; } = new AtOnce();
        public Dictionary<string, AtOnce> Points { get; set; } = new Dictionary<string, AtOnce>();
    }

    /// <summary>Tree navigation over the flat model.</summary>
    public sealed class ModelIndex
    {
        public FsmModel Model { get; }
        public Dictionary<string, Vertex> Vertices { get; } = new Dictionary<string, Vertex>();
        public Dictionary<string, Transition> Transitions { get; } = new Dictionary<string, Transition>();
        /// <summary>Owner state of each region.</summary>
        public Dictionary<string, Vertex> RegionOwner { get; } = new Dictionary<string, Vertex>();

        public ModelIndex(FsmModel model)
        {
            Model = model;
            foreach (var v in model.Vertices)
            {
                Vertices[v.Id] = v;
                foreach (var r in v.Regions) RegionOwner[r.Id] = v;
            }
            foreach (var t in model.Transitions) Transitions[t.Id] = t;
        }

        public Vertex Vertex(string id) => id != null && Vertices.TryGetValue(id, out var v) ? v : null;

        public Transition Transition(string id) => id != null && Transitions.TryGetValue(id, out var t) ? t : null;

        public bool IsRegion(string id) => id != null && RegionOwner.ContainsKey(id);

        /// <summary>Vertices drawn on the border of a state (entry/exit points of a state and connection point references).</summary>
        public bool IsBorderVertex(Vertex v) =>
            v.Type == VertexType.ConnectionPointRef ||
            ((v.Type == VertexType.EntryPoint || v.Type == VertexType.ExitPoint) && Vertices.ContainsKey(v.Parent));

        public IEnumerable<Vertex> ChildrenOf(string regionOrStateId) => Model.Vertices.Where(v => v.Parent == regionOrStateId);

        public IEnumerable<Vertex> ConnectionPoints(Vertex state) =>
            Model.Vertices.Where(v => v.Parent == state.Id && v.Type.IsPointType());

        public IEnumerable<Transition> Outgoing(string id) => Model.Transitions.Where(t => t.Source == id);

        public IEnumerable<Transition> Incoming(string id) => Model.Transitions.Where(t => t.Target == id);

        /// <summary>The state that directly contains <paramref name="v"/> (through a region, or as a connection point).</summary>
        public Vertex OwnerState(Vertex v)
        {
            if (IsBorderVertex(v)) return Vertex(v.Parent);
            return RegionOwner.TryGetValue(v.Parent ?? "", out var o) ? o : null;
        }

        /// <summary>Enclosing states, innermost first.</summary>
        public List<Vertex> Ancestors(Vertex v)
        {
            var output = new List<Vertex>();
            var seen = new HashSet<string> { v.Id };
            var o = OwnerState(v);
            while (o != null && seen.Add(o.Id))
            {
                output.Add(o);
                o = OwnerState(o);
            }
            return output;
        }

        public int Depth(Vertex v) => Ancestors(v).Count;

        public bool IsInside(Vertex v, string stateId) => Ancestors(v).Any(a => a.Id == stateId);

        public List<Vertex> Descendants(Vertex v) => Model.Vertices.Where(x => x != v && IsInside(x, v.Id)).ToList();

        public Vertex InitialOf(string regionId) =>
            Model.Vertices.FirstOrDefault(v => v.Parent == regionId && v.Type == VertexType.Initial);
    }
}
