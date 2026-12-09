using System;
using System.Collections.Generic;
using System.Linq;

namespace FsmEditor.Core
{
    /// <summary>Vertices and transitions copied to the clipboard.</summary>
    public sealed class ClipboardFragment
    {
        public List<Vertex> Vertices { get; set; } = new List<Vertex>();
        public List<Transition> Transitions { get; set; } = new List<Transition>();
    }

    /// <summary>
    /// The model being edited in a diagram, its selection and what is known about
    /// the other machines of the workspace, with every editing operation of the
    /// diagram editor. Operations that change the model call <see cref="Commit"/>,
    /// which asks the host to write the document; problems they refuse are
    /// reported through <see cref="Message"/>.
    /// </summary>
    public sealed class DiagramSession
    {
        private readonly Random _random = new Random();
        private int _pasteCount;

        public DiagramSession(FsmModel model)
        {
            Model = model;
            Reindex();
            ResetHeaders();
        }

        public FsmModel Model { get; private set; }
        public ModelIndex Index { get; private set; }
        public HashSet<string> Selection { get; set; } = new HashSet<string>();
        /// <summary>Machines referenced by submachine states, keyed by href.</summary>
        public IReadOnlyDictionary<string, SubmachineInfo> Submachines { get; set; } = new Dictionary<string, SubmachineInfo>();
        /// <summary>State machines in the workspace that can be used as submachines.</summary>
        public IReadOnlyList<MachineInfo> Machines { get; set; } = new List<MachineInfo>();

        /// <summary>Raised after a change that must be written to the document.</summary>
        public event EventHandler Committed;
        /// <summary>Raised with a short explanation when an operation is refused or needs attention.</summary>
        public event EventHandler<string> Message;

        public void ReplaceModel(FsmModel model)
        {
            Model = model;
            Reindex();
            ResetHeaders();
            Selection = new HashSet<string>(Selection.Where(id => Index.Vertices.ContainsKey(id) || Index.Transitions.ContainsKey(id)));
        }

        public void Reindex() => Index = new ModelIndex(Model);

        public void Commit()
        {
            Reindex();
            Model.NormalizeGroups();
            KeepHeaders();
            Committed?.Invoke(this, EventArgs.Empty);
        }

        public void Say(string message) => Message?.Invoke(this, message);

        public string RootRegion => Model.Regions[0].Id;

        // ---------------------------------------------------------------- names and ids

        public string NewId(string prefix)
        {
            const string chars = "0123456789abcdefghijklmnopqrstuvwxyz";
            string id;
            do
            {
                var suffix = new char[6];
                for (int i = 0; i < suffix.Length; i++) suffix[i] = chars[_random.Next(chars.Length)];
                id = prefix + "_" + new string(suffix);
            }
            while (Index.Vertices.ContainsKey(id) || Index.Transitions.ContainsKey(id) || Index.RegionOwner.ContainsKey(id));
            return id;
        }

        public string UniqueName(string baseName)
        {
            var names = UsedNames(null);
            if (!names.Contains(baseName)) return baseName;
            for (int i = 2; ; i++)
            {
                if (!names.Contains(baseName + i)) return baseName + i;
            }
        }

        // Names are the elements' identity in the file: unique in the machine (the machine's, the elements', the regions'
        // of an owner with several), unique on their state for points. A name ending with * is generated (saving gives
        // one to what has none) and isn't shown.

        private static bool IsNamed(VertexType t) =>
            t == VertexType.State || t == VertexType.Choice || t == VertexType.Junction || t == VertexType.Fork || t == VertexType.Join
            || t == VertexType.Final || t == VertexType.Terminate || t == VertexType.Comment;

        /// <summary>The names in use in the machine, but those of <paramref name="except"/> (an element or a region).</summary>
        public HashSet<string> UsedNames(object except)
        {
            var names = new HashSet<string> { Model.Name };
            void Regions(List<Region> list)
            {
                if (list.Count < 2) return;
                foreach (var r in list)
                {
                    if (r != except && r.Name.Length > 0) names.Add(r.Name);
                }
            }
            Regions(Model.Regions);
            foreach (var v in Model.Vertices)
            {
                if (v != except && IsNamed(v.Type) && v.Name.Length > 0) names.Add(v.Name);
                Regions(v.Regions);
            }
            return names;
        }

        /// <summary>
        /// The check of a name typed for <paramref name="e"/> (a <see cref="Vertex"/>, a <see cref="Region"/>, or the
        /// <see cref="FsmModel"/> itself): no spaces, '.' or '*', unique. An empty name gives the element a generated one
        /// when it is saved (the machine needs a name). The value is the name to set.
        /// </summary>
        public Check<string> NameCheck(object e, string value)
        {
            var n = JsWhitespace.Trim(value ?? "");
            if (n.Any(c => c == '.' || c == '*' || JsWhitespace.Contains(c))) return Check<string>.Fail("A name can't contain spaces, '.' or '*'.");
            if (n.Length == 0) return e == Model ? Check<string>.Fail("The state machine needs a name.") : Check<string>.Success("");
            var current = e is Vertex cv ? cv.Name : e is Region cr ? cr.Name : Model.Name;
            if (n == Format.Shown(current)) return Check<string>.Success(n);
            if (e is Vertex p && (p.Type == VertexType.EntryPoint || p.Type == VertexType.ExitPoint))
            {
                var owner = Index.Vertex(p.Parent);
                var mates = Model.Vertices.Where(q => q != p && (q.Type == VertexType.EntryPoint || q.Type == VertexType.ExitPoint)
                    && (owner != null ? q.Parent == owner.Id : Index.Vertex(q.Parent) == null));
                var reserved = n == "initial" || n == "history" || n == "deepHistory";
                if (mates.Any(q => q.Name == n) || reserved)
                {
                    return Check<string>.Fail($"'{n}' can't name this point: {(reserved ? "it names initial and history pseudostates" : "another point of its state has it")}.");
                }
                return Check<string>.Success(n);
            }
            if (UsedNames(e == Model ? null : e).Contains(n) && !(e == Model && n == Model.Name)) return Check<string>.Fail($"'{n}' is already used in this state machine: names are unique.");
            return Check<string>.Success(n);
        }

        /// <summary>Display name of the machine a submachine href points to.</summary>
        public string MachineLabel(string href)
        {
            if (Submachines.TryGetValue(href ?? "", out var info) && !string.IsNullOrEmpty(info.Name)) return info.Name;
            var known = Machines.FirstOrDefault(m => m.Href == href);
            if (known != null && known.Name.Length > 0) return known.Name;
            var file = href ?? "";
            file = file.Substring(file.LastIndexOf('/') + 1);
            return file.EndsWith(".fsm", StringComparison.Ordinal) ? file.Substring(0, file.Length - 4) : file;
        }

        /// <summary>Entry/exit points of a submachine state's referenced machine, as far as they could be resolved.</summary>
        public List<ConnectionPointInfo> SubmachinePoints(Vertex state)
        {
            if (state == null || state.Submachine.Length == 0) return new List<ConnectionPointInfo>();
            return Submachines.TryGetValue(state.Submachine, out var info) && info.Found ? info.Points : new List<ConnectionPointInfo>();
        }

        /// <summary>Name of the point <paramref name="id"/> in the machine referenced by <paramref name="state"/>.</summary>
        public string PointName(Vertex state, string id) => SubmachinePoints(state).FirstOrDefault(q => q.Id == id)?.Name ?? "";

        public List<Vertex> RefsOf(Vertex state) =>
            Model.Vertices.Where(v => v.Type == VertexType.ConnectionPointRef && v.Parent == state.Id).ToList();

        /// <summary>Points of the submachine not yet referenced on <paramref name="state"/>.</summary>
        public List<ConnectionPointInfo> FreePoints(Vertex state)
        {
            var used = new HashSet<string>(RefsOf(state).Select(r => r.Ref));
            return SubmachinePoints(state).Where(q => !used.Contains(q.Id)).ToList();
        }

        // ---------------------------------------------------------------- creating

        /// <summary>Places a new element of tool <paramref name="toolId"/> at <paramref name="p"/>. Returns it, or null when refused.</summary>
        public Vertex CreateVertex(string toolId, PointD p)
        {
            var def = Tools.ById(toolId);
            if (def?.Create == null || !Tools.Allowed(Model, toolId)) return null;
            Reindex();
            var v = def.Create(this);
            v.Id = NewId("v");
            if (v.Type.IsPointType())
            {
                var s = Geometry.StateAt(Index, p, new HashSet<string>());
                if (s != null && s.Submachine.Length > 0 && v.Type != VertexType.ConnectionPointRef)
                {
                    // On a submachine state, UML uses a reference to the submachine's own entry/exit point.
                    var kind = v.Type == VertexType.ExitPoint ? PointKind.Exit : PointKind.Entry;
                    v.Type = VertexType.ConnectionPointRef;
                    v.PointKind = kind;
                    v.Ref = "";
                    Say($"Added a connection point reference: pick the {(kind == PointKind.Exit ? "exit" : "entry")} point of '{MachineLabel(s.Submachine)}' it refers to.");
                }
                if (v.Type == VertexType.ConnectionPointRef)
                {
                    if (s == null || s.Submachine.Length == 0)
                    {
                        Say("Connection point references go on the border of a submachine state.");
                        return null;
                    }
                    var free = FreePoints(s);
                    var pick = free.FirstOrDefault(q => v.Ref.Length == 0 && q.Kind == v.PointKind) ?? free.FirstOrDefault();
                    if (pick != null)
                    {
                        v.Ref = pick.Id;
                        v.PointKind = pick.Kind;
                    }
                }
                if (s != null && v.Type != VertexType.ConnectionPointRef && s.Regions.Count == 0)
                {
                    Say($"Only composite states have entry and exit points: add a region to '{Or(Format.Shown(s.Name), "the state")}' first.");
                    return null;
                }
                if (s != null)
                {
                    v.Parent = s.Id;
                    Geometry.SnapToBorder(v, s, p);
                }
                else
                {
                    // Not on a state: a connection point of the state machine itself.
                    v.Parent = RootRegion;
                    v.Name = UniqueName(v.Type == VertexType.EntryPoint ? "in" : "out");
                    v.X = Geometry.Snap(p.X) - v.W / 2;
                    v.Y = Geometry.Snap(p.Y) - v.H / 2;
                }
            }
            else
            {
                v.X = Geometry.Snap(p.X - v.W / 2);
                v.Y = Geometry.Snap(p.Y - v.H / 2);
                var r = Geometry.RegionAt(Index, p, new HashSet<string>());
                v.Parent = r != null ? r.Id : RootRegion;
                var problem = RegionProblem(new[] { v }, v.Parent);
                if (problem != null)
                {
                    Say(problem);
                    return null;
                }
            }
            Model.Vertices.Add(v);
            Reindex();
            FitInRegion(v, null, false);
            Selection = new HashSet<string> { v.Id };
            Commit();
            return v;
        }

        /// <summary>Adds a reference for every unreferenced point (or only <paramref name="only"/>): entries on the left border, exits on the right.</summary>
        public void AddAllReferences(Vertex state, ConnectionPointInfo only = null)
        {
            var free = only != null ? new List<ConnectionPointInfo> { only } : FreePoints(state);
            if (free.Count == 0) return;
            foreach (var kind in new[] { PointKind.Entry, PointKind.Exit })
            {
                var list = free.Where(q => q.Kind == kind).ToList();
                var existing = RefsOf(state).Count(r => r.PointKind == kind);
                var total = list.Count + existing;
                for (int i = 0; i < list.Count; i++)
                {
                    var v = new Vertex
                    {
                        Id = NewId("v"),
                        Type = VertexType.ConnectionPointRef,
                        Ref = list[i].Id,
                        PointKind = kind,
                        Parent = state.Id,
                        W = 16,
                        H = 16,
                    };
                    var y = state.Y + state.H * (existing + i + 1) / (total + 1);
                    Geometry.SnapToBorder(v, state, new PointD(kind == PointKind.Entry ? state.X : state.X + state.W, y));
                    Model.Vertices.Add(v);
                    Reindex();
                }
            }
            // Leave room for the captions under the points.
            var old = BoxOf(state);
            state.H = Math.Max(state.H, 40 + 24 * Math.Max(free.Count(q => q.Kind == PointKind.Entry), free.Count(q => q.Kind == PointKind.Exit)));
            FitInRegion(state, old, false);
            Commit();
        }

        public void AddRegion(Vertex state)
        {
            var old = BoxOf(state);
            if (state.Regions.Count == 0)
            {
                // Make room for the region below the name compartment.
                state.W = Math.Max(state.W, 220);
                state.H = Math.Max(state.H, Geometry.HeaderHeight(Model, state) + 120);
                state.Regions.Add(new Region { Id = NewId("r") });
                _layoutHeader[state.Id] = HeaderOf(state);
            }
            else
            {
                // The new region comes after the others, which keep their sizes.
                KeepRegionSizes(state);
                var size = state.RegionLayout == RegionLayout.Horizontal ? 160 : 100;
                if (state.RegionLayout == RegionLayout.Horizontal) state.W += size;
                else state.H += size;
                state.Regions.Add(new Region { Id = NewId("r"), Size = size });
            }
            Reindex();
            FollowBorder(state, old);
            FitInRegion(state, old, false);
            Selection = new HashSet<string> { state.Id };
            Commit();
        }

        public void RemoveRegion(Vertex state, string regionId)
        {
            // Its last region: the state would keep entry or exit points that only composite states have.
            if (state.Regions.Count == 1 && Model.Vertices.Any(p => p.Parent == state.Id && (p.Type == VertexType.EntryPoint || p.Type == VertexType.ExitPoint)))
            {
                Say($"'{Or(Format.Shown(state.Name), "The state")}' has entry or exit points, which only composite states have: remove them first.");
                return;
            }
            var doomed = new HashSet<string>();
            foreach (var v in Model.Vertices)
            {
                if (v.Parent != regionId) continue;
                doomed.Add(v.Id);
                foreach (var d in Index.Descendants(v)) doomed.Add(d.Id);
            }
            var i = state.Regions.FindIndex(r => r.Id == regionId);
            if (i >= 0 && state.Regions.Count > 1)
            {
                // The state shrinks by the region's size, and the later regions move back with their contents.
                var old = BoxOf(state);
                KeepRegionSizes(state);
                var size = state.Regions[i].Size ?? 0;
                var horizontal = state.RegionLayout == RegionLayout.Horizontal;
                ShiftRegions(state, i + 1, state.Regions.Count - 1, horizontal ? -size : 0, horizontal ? 0 : -size);
                if (horizontal) state.W -= size;
                else state.H -= size;
                FollowBorder(state, old);
            }
            state.Regions = state.Regions.Where(r => r.Id != regionId).ToList();
            RemoveVertices(doomed, new HashSet<string>());
            Commit();
        }

        public void AddInternalTransition(Vertex state)
        {
            Model.Transitions.Add(new Transition
            {
                Id = NewId("t"),
                Source = state.Id,
                Target = state.Id,
                Kind = TransitionKind.Internal,
                Triggers = { "event" },
                Action = "action()",
            });
            Commit();
        }

        // ---------------------------------------------------------------- deleting

        public void RemoveVertices(ISet<string> ids, ISet<string> transitionIds)
        {
            Model.Vertices = Model.Vertices.Where(v => !ids.Contains(v.Id)).ToList();
            Model.Transitions = Model.Transitions
                .Where(t => !transitionIds.Contains(t.Id) && !ids.Contains(t.Source) && !ids.Contains(t.Target))
                .ToList();
            var alive = new HashSet<string>(Model.Vertices.Select(v => v.Id).Concat(Model.Transitions.Select(t => t.Id)).Concat(AllRegions().Select(r => r.Id)))
            {
                MachineAnchor,
            };
            // An anchor that named nothing in the file (U+E001/U+E002 and its reference) is kept as it is.
            foreach (var v in Model.Vertices)
            {
                v.Anchors = v.Anchors.Where(a => alive.Contains(a) || a.StartsWith(Format.Unresolved, StringComparison.Ordinal) || a.StartsWith(Format.UnresolvedAnchor, StringComparison.Ordinal)).ToList();
            }
            Selection = new HashSet<string>(Selection.Where(alive.Contains));
            Reindex();
        }

        public void DeleteSelection()
        {
            if (Selection.Count == 0) return;
            var vs = new HashSet<string>();
            var ts = new HashSet<string>();
            foreach (var id in Selection)
            {
                var v = Index.Vertex(id);
                if (v != null)
                {
                    vs.Add(id);
                    foreach (var d in Index.Descendants(v)) vs.Add(d.Id);
                }
                else if (Index.Transition(id) != null)
                {
                    ts.Add(id);
                }
            }
            RemoveVertices(vs, ts);
            Selection.Clear();
            Commit();
        }

        public void RemoveTransition(Transition t)
        {
            Model.Transitions.Remove(t);
            Selection.Remove(t.Id);
            Commit();
        }

        // ---------------------------------------------------------------- connecting

        /// <summary>
        /// Draws a transition from <paramref name="source"/> to <paramref name="targetId"/>, or attaches a comment.
        /// Returns the new transition, or null when none was created.
        /// </summary>
        public Transition Connect(Vertex source, string targetId)
        {
            if (source.Type == VertexType.Comment)
            {
                if (targetId == source.Id) return null;
                if (!source.Anchors.Contains(targetId)) source.Anchors.Add(targetId);
                Selection = new HashSet<string> { source.Id };
                Commit();
                return null;
            }
            var target = Index.Vertex(targetId);
            if (target == null) return null;
            if (target.Type == VertexType.Comment)
            {
                if (!target.Anchors.Contains(source.Id)) target.Anchors.Add(source.Id);
                Commit();
                return null;
            }
            // An initial or history pseudostate has one transition: drawn again, it moves to the new target (to the same one, nothing changes).
            var existing = StartTransition(source);
            if (existing != null)
            {
                Selection = new HashSet<string> { existing.Id };
                if (existing.Target != target.Id) Reconnect(existing, false, target);
                return existing;
            }
            var problem = ConnectProblem(source, target);
            if (problem != null)
            {
                Say(problem);
                return null;
            }
            // UML: a transition leaving an entry point is local.
            var t = new Transition { Id = NewId("t"), Source = source.Id, Target = target.Id, Kind = source.Type == VertexType.EntryPoint ? TransitionKind.Local : TransitionKind.External };
            Model.Transitions.Add(t);
            Selection = new HashSet<string> { t.Id };
            Commit();
            return t;
        }

        /// <summary>Initial and history pseudostates: the file holds their one transition's target and action only.</summary>
        public static bool IsStart(Vertex v) =>
            v != null && (v.Type == VertexType.Initial || v.Type == VertexType.ShallowHistory || v.Type == VertexType.DeepHistory);

        /// <summary>Does <paramref name="t"/> have triggers, a guard, conditions or a kind other than external?</summary>
        private static bool BeyondAction(Transition t) =>
            t.Triggers.Count > 0 || t.Guard.Length > 0 || t.Precondition.Length > 0 || t.Postcondition.Length > 0 || t.Kind != TransitionKind.External;

        /// <summary>Why a transition leaving <paramref name="v"/> (an initial or history pseudostate) can't have triggers, a guard, conditions or a kind.</summary>
        public static string StartOnly(Vertex v) =>
            $"A transition leaving a{(v.Type == VertexType.Initial ? "n initial" : " history")} pseudostate holds its target and an action only.";

        /// <summary>May a transition from <paramref name="source"/> to <paramref name="target"/> have triggers? Only one leaving a state (a pseudostate's are taken at once), and not into a join.</summary>
        public static bool TakesTriggers(Vertex source, Vertex target) =>
            source != null && source.Type == VertexType.State && !(target != null && target.Type == VertexType.Join);

        public const string NoTriggers = "A transition leaving a pseudostate, or entering a join, cannot have triggers.";

        /// <summary>
        /// May a transition from <paramref name="source"/> to <paramref name="target"/> have a guard (a precondition, in a
        /// protocol machine)? Not one leaving an initial or history pseudostate, a fork or an entry point (whose
        /// transitions are all taken), or entering a join.
        /// </summary>
        public static bool TakesGuard(Vertex source, Vertex target) =>
            source != null && !IsStart(source) && source.Type != VertexType.Fork && source.Type != VertexType.EntryPoint
            && !(target != null && target.Type == VertexType.Join);

        public static string NoGuard(FsmModel model) =>
            $"A transition leaving a fork or an entry point, or entering a join, cannot have a {(model.Kind == MachineKind.Protocol ? "precondition" : "guard")}.";

        /// <summary>
        /// Are <paramref name="a"/> and <paramref name="b"/> in different regions of the innermost state (or the machine)
        /// containing both, as a fork's targets and a join's sources must be (14.5.6.7)?
        /// </summary>
        private bool Orthogonal(Vertex a, Vertex b)
        {
            var lca = Index.Ancestors(a).FirstOrDefault(x => Index.IsInside(b, x.Id));
            var ra = StateRegionOf(a, lca);
            var rb = StateRegionOf(b, lca);
            return ra != null && rb != null && ra != rb;
        }

        /// <summary>The region of <paramref name="state"/> (null: the machine's top-level regions) holding <paramref name="v"/>, itself or through the states around it.</summary>
        private string StateRegionOf(Vertex v, Vertex state)
        {
            foreach (var w in new[] { v }.Concat(Index.Ancestors(v)))
            {
                if (state != null ? Index.RegionOwner.TryGetValue(w.Parent ?? "", out var o) && o == state : Model.Regions.Any(r => r.Id == w.Parent)) return w.Parent;
            }
            return null;
        }

        /// <summary>
        /// The kinds <paramref name="t"/> can be, its own included: external; internal, leaving a state; local, from a
        /// composite state or an entry point to what it contains.
        /// </summary>
        public List<TransitionKind> KindOptions(Transition t)
        {
            var s = Index.Vertex(t.Source);
            var local = LocalOk(s, Index.Vertex(t.Target));
            var internalOk = s != null && s.Type == VertexType.State;
            // UML: a transition leaving an entry point is local, never external.
            var external = s == null || s.Type != VertexType.EntryPoint;
            return new[] { TransitionKind.External, TransitionKind.Local, TransitionKind.Internal }
                .Where(k => k == t.Kind || (k == TransitionKind.External && external) || (k == TransitionKind.Local && local) || (k == TransitionKind.Internal && internalOk)).ToList();
        }

        /// <summary>May a transition from <paramref name="s"/> to <paramref name="g"/> be local: from a composite state or an entry point to what it contains?</summary>
        private bool LocalOk(Vertex s, Vertex g)
        {
            // The machine's own entry point: everything is inside the machine.
            if (s != null && s.Type == VertexType.EntryPoint && Index.Vertex(s.Parent) == null) return g != null;
            var container = s == null ? null : s.Type == VertexType.EntryPoint ? s.Parent : s.Id;
            // To the state itself, its border, as UML's figure of local transitions draws it (14.2.4.9).
            return s != null && ((s.Type == VertexType.State && s.Regions.Count > 0) || s.Type == VertexType.EntryPoint) && g != null && (Index.IsInside(g, container) || g.Id == container);
        }

        private const string ElseOnly = "[else] is only allowed on the branches of a choice, junction, exit point or exit reference.";

        private static string Or(string a, string b) => a.Length > 0 ? a : b;

        /// <summary>A comment's anchor to the state machine itself (which has no id of its own).</summary>
        public const string MachineAnchor = "";

        /// <summary>Every region: the machine's and its states'.</summary>
        public IEnumerable<Region> AllRegions() => Model.Regions.Concat(Model.Vertices.SelectMany(v => v.Regions));

        /// <summary>Does another branch of <paramref name="s"/> (a choice, junction, exit point or exit reference) than <paramref name="t"/> have [else] (its guard, or in a protocol machine its precondition)?</summary>
        public static bool ElseTaken(FsmModel model, Vertex s, Transition t) =>
            s != null && model.Transitions.Any(x => x != t && x.Source == s.Id && (model.Kind == MachineKind.Protocol ? x.Precondition : x.Guard).Trim() == "else");

        public static string ElseTakenMessage(Vertex s) =>
            $"This {(s.Type == VertexType.ConnectionPointRef ? "exit reference" : s.Type.Title().ToLowerInvariant())} already has an [else] branch.";

        /// <summary>The transitions leaving an entry or exit point that break its rule (inside its state; outside it), with the message.</summary>
        private Dictionary<string, string> PointViolations()
        {
            var out_ = new Dictionary<string, string>();
            string Nm(Vertex x) => $"'{Or(Format.Shown(x.Name), x.Type.Title())}'";
            foreach (var t in Model.Transitions)
            {
                var p = Index.Vertex(t.Source);
                var g = Index.Vertex(t.Target);
                var s = p != null && (p.Type == VertexType.EntryPoint || p.Type == VertexType.ExitPoint) ? Index.Vertex(p.Parent) : null;
                if (s == null || g == null) continue;
                var inside = Index.IsInside(g, s.Id);
                if (p.Type == VertexType.EntryPoint && !inside) out_[t.Id] = $"{Nm(g)} is the target of entry point '{Format.Shown(p.Name)}': it stays inside {Nm(s)}.";
                // An exit point may lead back to its own state, or to one of its entry points (14.2.4.9).
                var back = g == s || (g.Type == VertexType.EntryPoint && g.Parent == s.Id);
                if (p.Type == VertexType.ExitPoint && inside && !back) out_[t.Id] = $"{Nm(g)} is the target of exit point '{Format.Shown(p.Name)}': it stays outside {Nm(s)}, or is {Nm(s)} itself or one of its entry points.";
            }
            return out_;
        }

        /// <summary>Why moving vertices to the regions of <paramref name="moves"/> (vertex → region id) would break the rule of a point's transition, or null.</summary>
        public string MoveProblem(IReadOnlyDictionary<Vertex, string> moves)
        {
            var before = PointViolations();
            var old = moves.Keys.ToDictionary(v => v, v => v.Parent);
            foreach (var m in moves) m.Key.Parent = m.Value;
            Reindex();
            var after = PointViolations();
            foreach (var o in old) o.Key.Parent = o.Value;
            Reindex();
            return after.Where(a => !before.ContainsKey(a.Key)).Select(a => a.Value).FirstOrDefault();
        }

        /// <summary>
        /// Can a transition be drawn from <paramref name="v"/> (its ⊕ handle, the transition tool)? Not from a final state, a
        /// terminate, an entry reference or an exit point of the state machine.
        /// </summary>
        public bool CanStartFrom(Vertex v) =>
            !(v.Type == VertexType.Final || v.Type == VertexType.Terminate || (v.Type == VertexType.ConnectionPointRef && v.PointKind == PointKind.Entry)
              || (v.Type == VertexType.ExitPoint && Index.Vertex(v.Parent) == null));

        /// <summary>The one transition of an initial or history pseudostate, which drawing from it again moves to the new target.</summary>
        private Transition StartTransition(Vertex v) => IsStart(v) ? Model.Transitions.FirstOrDefault(t => t.Source == v.Id) : null;

        /// <summary>Can a connection drawn from <paramref name="source"/> end on element <paramref name="id"/> (a vertex, or a transition for a comment's anchor)?</summary>
        public bool CanConnect(Vertex source, string id)
        {
            if (source.Type == VertexType.Comment)
            {
                return id != source.Id && (Index.Vertex(id) != null || Index.Transition(id) != null || id == MachineAnchor || AllRegions().Any(r => r.Id == id));
            }
            var target = Index.Vertex(id);
            if (target == null) return false;
            if (target.Type == VertexType.Comment) return true;
            var existing = StartTransition(source);
            if (existing != null) return CanReconnect(existing, false, target);
            return ConnectProblem(source, target) == null;
        }

        /// <summary>Can the source (<paramref name="atSource"/>) or the target of <paramref name="t"/> move to <paramref name="v"/>?</summary>
        public bool CanReconnect(Transition t, bool atSource, Vertex v)
        {
            if ((atSource ? t.Source : t.Target) == v.Id) return true;
            var source = atSource ? v : Index.Vertex(t.Source);
            var target = atSource ? Index.Vertex(t.Target) : v;
            return source != null && target != null && TransitionProblem(t, source, target) == null;
        }

        /// <summary>Can <paramref name="t"/> be reversed (its target becomes its source)?</summary>
        public bool CanReverse(Transition t)
        {
            var s = Index.Vertex(t.Source);
            var g = Index.Vertex(t.Target);
            return s != null && g != null && TransitionProblem(t, g, s) == null;
        }

        /// <summary>Can state <paramref name="v"/> become a submachine state? Not with regions or entry and exit points of its own.</summary>
        public bool CanBeSubmachine(Vertex v) =>
            v.Regions.Count == 0 && Model.Vertices.Where(p => p.Parent == v.Id).All(p => p.Type == VertexType.ConnectionPointRef);

        /// <summary>Can submachine state <paramref name="v"/> stop being one? Not with connection point references.</summary>
        public bool CanBePlain(Vertex v) => !Model.Vertices.Any(p => p.Parent == v.Id && p.Type == VertexType.ConnectionPointRef);

        /// <summary>
        /// Why transition <paramref name="t"/> can't go from <paramref name="source"/> to <paramref name="target"/> (reconnected or
        /// reversed), or null when it can: as drawing it would be, and as the file holds it.
        /// </summary>
        private string TransitionProblem(Transition t, Vertex source, Vertex target)
        {
            var problem = ConnectProblem(source, target, t);
            if (problem != null) return problem;
            if (t.Kind == TransitionKind.Internal && source != target) return "An internal transition stays on its state.";
            if (t.Kind == TransitionKind.Local && !LocalOk(source, target)) return "A local transition goes from a composite state or an entry point to what it contains.";
            if (source.Type == VertexType.EntryPoint && t.Kind != TransitionKind.Local) return "A transition leaving an entry point is local.";
            if (IsStart(source) && BeyondAction(t)) return StartOnly(source);
            if (t.Guard.Trim() == "else" && !Labels.AllowsElse(source)) return ElseOnly;
            if (Model.Kind == MachineKind.Protocol && t.Precondition.Trim() == "else" && !Labels.AllowsElse(source)) return ElseOnly;
            if (Labels.AllowsElse(source) && (Model.Kind == MachineKind.Protocol ? t.Precondition : t.Guard).Trim() == "else" && ElseTaken(Model, source, t)) return ElseTakenMessage(source);
            if (t.Triggers.Count > 0 && !TakesTriggers(source, target)) return NoTriggers;
            if ((t.Guard.Length > 0 || (Model.Kind == MachineKind.Protocol && t.Precondition.Length > 0)) && !TakesGuard(source, target)) return NoGuard(Model);
            return null;
        }

        /// <summary>
        /// Why vertices <paramref name="vs"/> can't all be in region <paramref name="regionId"/>, or null when they can: a region
        /// has one initial, one shallow and one deep history pseudostate at most (the file holds one).
        /// </summary>
        private string RegionProblem(IReadOnlyCollection<Vertex> vs, string regionId)
        {
            var ids = new HashSet<string>(vs.Select(v => v.Id));
            foreach (var type in new[] { VertexType.Initial, VertexType.ShallowHistory, VertexType.DeepHistory })
            {
                var n = vs.Count(v => v.Type == type);
                if (n > 0 && (n > 1 || Model.Vertices.Any(x => x.Parent == regionId && x.Type == type && !ids.Contains(x.Id))))
                {
                    return $"This region already has {(type == VertexType.Initial ? "an initial pseudostate" : $"a {type.Title().ToLowerInvariant()}")}.";
                }
            }
            return null;
        }

        /// <summary>Why pseudostate <paramref name="v"/> can't become a <paramref name="type"/>, or null when it can.</summary>
        private string TypeProblem(Vertex v, VertexType type)
        {
            if (type == v.Type) return null;
            var outs = Model.Transitions.Where(t => t.Source == v.Id).ToList();
            var a = v.Clone();
            a.Type = type;
            if (type == VertexType.Terminate && outs.Count > 0) return "A terminate cannot have outgoing transitions.";
            if (type == VertexType.Fork || type == VertexType.Join || type == VertexType.EntryPoint || type == VertexType.ExitPoint)
            {
                foreach (var t in outs)
                {
                    var problem = TransitionProblem(t, a, Index.Vertex(t.Target) ?? a);
                    if (problem != null) return problem;
                }
                foreach (var t in Model.Transitions.Where(t => t.Target == v.Id))
                {
                    var problem = Index.Vertex(t.Source) is Vertex s ? TransitionProblem(t, s, a) : null;
                    if (problem != null) return problem;
                }
            }
            if (!IsStart(a)) return null;
            if (type == VertexType.Initial && Model.Transitions.Any(t => t.Target == v.Id)) return "An initial pseudostate cannot be the target of a transition.";
            if (outs.Count > 1) return $"A{(type == VertexType.Initial ? "n initial pseudostate" : " history pseudostate")} has one transition only.";
            if (outs.Any(BeyondAction)) return StartOnly(a);
            return RegionProblem(new[] { a }, v.Parent);
        }

        /// <summary>The kinds pseudostate <paramref name="v"/> can be swapped for (its own included): those the file can hold it as, with its transitions and region, and the machine can have.</summary>
        public List<VertexType> TypeOptions(Vertex v) =>
            (Tools.Swappable.FirstOrDefault(g => g.Contains(v.Type)) ?? new VertexType[0])
                .Where(t => TypeProblem(v, t) == null && (t == v.Type || Tools.Allowed(Model, t.Key()))).ToList();

        /// <summary>
        /// Why a transition can't go from <paramref name="source"/> to <paramref name="target"/>, or null when it can
        /// (<paramref name="moving"/>: the transition being reconnected).
        /// </summary>
        private string ConnectProblem(Vertex source, Vertex target, Transition moving = null)
        {
            if (source.Type == VertexType.ConnectionPointRef && source.PointKind == PointKind.Entry)
            {
                return "An entry reference only receives transitions; execution continues inside the submachine.";
            }
            if (target.Type == VertexType.ConnectionPointRef && target.PointKind == PointKind.Exit)
            {
                return "An exit reference only has outgoing transitions; it is reached when the submachine exits.";
            }
            if (source.Type == VertexType.Final || source.Type == VertexType.Terminate)
            {
                return $"A {source.Type.Title().ToLowerInvariant()} cannot have outgoing transitions.";
            }
            if (target.Type == VertexType.Initial) return "An initial pseudostate cannot be the target of a transition.";
            if (source.Type == VertexType.Fork && target.Type != VertexType.State && target.Type != VertexType.Final) return "A transition leaving a fork must target a state.";
            if (target.Type == VertexType.Join && source.Type != VertexType.State) return "A transition entering a join must come from a state.";
            if (source.Type == VertexType.Fork && Model.Transitions.Any(t => t.Source == source.Id && t != moving && Index.Vertex(t.Target) is Vertex other && !Orthogonal(other, target)))
            {
                return "The targets of a fork are in different orthogonal regions.";
            }
            if (target.Type == VertexType.Join && Model.Transitions.Any(t => t.Target == target.Id && t != moving && Index.Vertex(t.Source) is Vertex other && !Orthogonal(other, source)))
            {
                return "The sources of a join are in different orthogonal regions.";
            }
            var sourceState = Index.Vertex(source.Parent);
            if (source.Type == VertexType.ExitPoint && sourceState == null) return "An exit point of the state machine has no outgoing transitions: the submachine state using it continues from its reference.";
            if (target.Type == VertexType.EntryPoint && Index.Vertex(target.Parent) == null) return "An entry point of the state machine has no incoming transitions: the submachine state using it enters through its reference.";
            if (source.Type == VertexType.EntryPoint && sourceState != null && !Index.IsInside(target, sourceState.Id) && target.Id != sourceState.Id) return "A transition leaving an entry point goes to a vertex inside its state, or to the state itself.";
            // Its state is left through it: from inside, or from the state itself.
            var targetState = Index.Vertex(target.Parent);
            if (target.Type == VertexType.ExitPoint && targetState != null && source.Id != targetState.Id && !Index.IsInside(source, targetState.Id))
            {
                return "A transition entering an exit point comes from inside its state, or from the state itself.";
            }
            if (source.Type == VertexType.EntryPoint && sourceState != null)
            {
                // To one of its state's exit points, the state is left at once: that is the entry point's only transition.
                bool OwnExit(Vertex v) => v != null && v.Type == VertexType.ExitPoint && v.Parent == sourceState.Id;
                var outs = Model.Transitions.Where(t => t.Source == source.Id && t != moving).ToList();
                if (outs.Count > 0 && (OwnExit(target) || outs.Any(t => OwnExit(Index.Vertex(t.Target)))))
                {
                    return "An entry point leading to an exit point of its state has no other transition.";
                }
            }
            // Back into the same state, as an external self-transition may (14.2.4.9): an exit point to its state or one of
            // its entry points, and the submachine state or one of its exit references to an entry reference.
            if (source.Type == VertexType.ExitPoint && sourceState != null && Index.IsInside(target, sourceState.Id) && !(target.Type == VertexType.EntryPoint && target.Parent == sourceState.Id))
            {
                return "A transition leaving an exit point goes to a vertex outside its state, to the state itself or to one of its entry points.";
            }
            if (target.Type == VertexType.ConnectionPointRef && target.PointKind == PointKind.Entry && Index.IsInside(source, target.Parent)
                && !(source.Type == VertexType.ConnectionPointRef && source.PointKind == PointKind.Exit && source.Parent == target.Parent))
            {
                return "A transition into an entry reference comes from outside its submachine state, from the state itself or from one of its exit references.";
            }
            if (source.Type == VertexType.EntryPoint)
            {
                // One transition into each region of its state (of the machine, for the machine's own).
                var state = Index.Vertex(source.Parent);
                var region = StateRegionOf(target, state);
                if (region != null && Model.Transitions.Any(t => t.Source == source.Id && t != moving && Index.Vertex(t.Target) is Vertex g && StateRegionOf(g, state) == region))
                {
                    return "An entry point has one transition into each region.";
                }
            }
            if (source.Type == VertexType.Initial || source.Type == VertexType.ShallowHistory || source.Type == VertexType.DeepHistory)
            {
                if (Model.Transitions.Any(t => t.Source == source.Id && t != moving))
                {
                    return $"A{(source.Type == VertexType.Initial ? "n initial pseudostate" : " history pseudostate")} has one transition only.";
                }
            }
            return null;
        }

        /// <summary>
        /// Moves the source (<paramref name="atSource"/>) or the target of <paramref name="t"/> to <paramref name="v"/>. Its bend
        /// points stay, unless it becomes or stops being a state's self-transition loop, whose bend points are its corners.
        /// </summary>
        public void Reconnect(Transition t, bool atSource, Vertex v)
        {
            if ((atSource ? t.Source : t.Target) == v.Id) return;
            var source = atSource ? v : Index.Vertex(t.Source);
            var target = atSource ? Index.Vertex(t.Target) : v;
            if (source == null || target == null) return;
            var problem = TransitionProblem(t, source, target);
            if (problem != null)
            {
                Say(problem);
                return;
            }
            var wasLoop = Geometry.IsLoop(Index, t);
            if (atSource) t.Source = v.Id;
            else t.Target = v.Id;
            if (Geometry.IsLoop(Index, t) != wasLoop) t.Points.Clear();
            Commit();
        }

        // ---------------------------------------------------------------- transitions

        /// <summary>Adds a bend point at <paramref name="p"/>, on the segment nearest to it.</summary>
        public void AddWaypoint(Transition t, PointD p)
        {
            if (Geometry.IsLoop(Index, t)) return; // a self-transition loop has no bend points but its corners
            var pts = Geometry.Route(Index, t);
            if (pts == null) return;
            var hook = Geometry.HookLength(Index, t);
            if (t.Points.Count == 0) t.Points = pts.Skip(1 + hook).Take(pts.Count - 2 - hook).Select(q => new PointD(Num.Round(q.X), Num.Round(q.Y))).ToList();
            var full = Geometry.Route(Index, t);
            int best = 0;
            var bestD = double.PositiveInfinity;
            for (int i = 0; i < full.Count - 1; i++)
            {
                var d = Geometry.DistToSegment(p, full[i], full[i + 1]);
                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }
            // A segment of the hook (or the one leaving it) puts the new point first.
            t.Points.Insert(Math.Max(0, best - hook), new PointD(Geometry.Snap(p.X), Geometry.Snap(p.Y)));
            Selection = new HashSet<string> { t.Id };
            Commit();
        }

        /// <summary>
        /// Drags corner <paramref name="index"/> (in drawing order) of a state's self-transition loop to <paramref name="p"/>.
        /// The far corner resizes the loop and moves it to the state's corner in its quadrant; each other corner moves its
        /// leg and slides the leg's end along the state's edge. The loop then keeps its three corners as bend points.
        /// </summary>
        public void MoveLoopCorner(Transition t, int index, PointD p)
        {
            var s = Index.Vertex(t.Source);
            if (s == null || !Geometry.IsLoop(Index, t)) return;
            var f = Geometry.Loop(t, s);
            if (index == 1)
            {
                var right = p.X >= s.X + s.W / 2;
                var below = p.Y > s.Y + s.H / 2;
                // Moved to another corner of the state, the loop is mirrored.
                if (right != f.Right) f.Hx = 2 * s.X + s.W - f.Hx;
                if (below != f.Below) f.Vy = 2 * s.Y + s.H - f.Vy;
                f.Right = right;
                f.Below = below;
                f.Cx = p.X;
                f.Cy = p.Y;
            }
            else if ((index == 0) == f.StartsOnTopOrBottom)
            {
                f.Hx = p.X;
                f.Cy = p.Y;
            }
            else
            {
                f.Cx = p.X;
                f.Vy = p.Y;
            }
            t.Points = Geometry.ClampLoop(f, s).Corners();
        }

        public void RemoveWaypoint(Transition t, int index)
        {
            if (index < 0 || index >= t.Points.Count) return;
            if (Geometry.IsLoop(Index, t)) t.Points.Clear(); // back to the default loop
            else t.Points.RemoveAt(index);
            Commit();
        }

        public void Straighten(Transition t)
        {
            t.Points.Clear();
            t.LabelOffset = null;
            Commit();
        }

        public void Reverse(Transition t)
        {
            var s = Index.Vertex(t.Source);
            var g = Index.Vertex(t.Target);
            // Reversed, the target becomes the source: offered (CanReverse) when it could be drawn that way.
            if (g == null || s == null || TransitionProblem(t, g, s) != null) return;
            (t.Source, t.Target) = (t.Target, t.Source);
            // A self-transition loop's bend points are its corners, in drawing order: reversed, they would reshape it.
            if (!Geometry.IsLoop(Index, t)) t.Points.Reverse();
            Commit();
        }

        public void SetKind(Transition t, TransitionKind kind)
        {
            t.Kind = kind;
            if (kind == TransitionKind.Internal)
            {
                t.Target = t.Source;
                t.Points.Clear();
            }
            Commit();
        }

        /// <summary>Applies a label typed on the diagram. Returns an error message, or null when applied.</summary>
        public string ApplyLabel(Transition t, string text)
        {
            var err = Labels.ApplyLabel(Model, t, text, Index.Vertex(t.Source));
            if (err == null) Commit();
            return err;
        }

        // ---------------------------------------------------------------- vertices

        /// <summary>Swaps a pseudostate for another kind of its group, keeping its center.</summary>
        public void ChangeType(Vertex v, VertexType type)
        {
            var problem = TypeProblem(v, type);
            if (problem != null)
            {
                Say(problem);
                return;
            }
            var c = v.Center;
            var old = BoxOf(v);
            v.Type = type;
            (v.W, v.H) = type.DefaultSize();
            v.X = c.X - v.W / 2;
            v.Y = c.Y - v.H / 2;
            FitInRegion(v, old, false);
            Commit();
        }

        /// <summary>Sets the color of a vertex or transition (<paramref name="key"/> null) or of one of its items; null or empty clears it.</summary>
        public void SetColor(Vertex v, string key, string color) => SetColor(c => v.Color = c, v.ItemColors, key, color);

        /// <inheritdoc cref="SetColor(Vertex, string, string)"/>
        public void SetColor(Transition t, string key, string color) => SetColor(c => t.Color = c, t.ItemColors, key, color);

        private void SetColor(Action<string> setOwn, Dictionary<string, string> items, string key, string color)
        {
            var c = ElementColors.IsColor(color) ? color : "";
            if (key == null) setOwn(c);
            else if (c.Length > 0) items[key] = c;
            else items.Remove(key);
            Commit();
        }

        public bool SetSubmachine(Vertex v, string href)
        {
            if (href.Length > 0 && v.Regions.Count > 0)
            {
                Say("Remove the regions first: a submachine state cannot own regions.");
                return false;
            }
            var points = Model.Vertices.Where(p => p.Parent == v.Id && p.Type != VertexType.Comment).ToList();
            if (href.Length > 0 && points.Any(p => p.Type != VertexType.ConnectionPointRef))
            {
                Say("Remove the entry and exit points first: a submachine state has references to its submachine's points instead.");
                return false;
            }
            if (href.Length == 0 && points.Any(p => p.Type == VertexType.ConnectionPointRef))
            {
                Say("Remove the connection point references first: only a submachine state has them.");
                return false;
            }
            v.Submachine = href;
            Commit();
            return true;
        }

        // ---------------------------------------------------------------- layout
        // Elements inside a composite state's region stay inside it: what would leave it grows the region,
        // its state and the states around it in turn, and moving back during the same drag undoes that.

        /// <summary>Space kept between a region's border and the elements in it.</summary>
        public const double FitMargin = 10;
        /// <summary>Smallest extent of a region along its state's region layout.</summary>
        public const double MinRegion = 40;

        /// <summary>
        /// Header height each composite state's regions were laid out for (by state id): when its internal
        /// activities change it, the state grows or shrinks by the difference and its regions' contents move
        /// with them. Reset whenever the model comes from the document.
        /// </summary>
        private Dictionary<string, double> _layoutHeader = new Dictionary<string, double>();

        private static RectD BoxOf(Vertex v) => new RectD(v.X, v.Y, v.W, v.H);

        private double HeaderOf(Vertex s) => Geometry.HeaderHeight(Model, s);

        private List<RegionRect> RectsOf(Vertex s) => Geometry.RegionRects(Model, s);

        /// <summary>The composite state owning region <paramref name="id"/>, or null.</summary>
        private Vertex RegionOwnerOf(string id) => Index.RegionOwner.TryGetValue(id ?? "", out var s) ? s : null;

        /// <summary>Records the current header height of every composite state.</summary>
        private void ResetHeaders()
        {
            _layoutHeader = new Dictionary<string, double>();
            foreach (var v in Model.Vertices)
            {
                if (v.Regions.Count > 0) _layoutHeader[v.Id] = HeaderOf(v);
            }
        }

        /// <summary>Geometry of every element (with region sizes and bend points), for <see cref="Restore"/>.</summary>
        public sealed class LayoutSnapshot
        {
            internal List<(Vertex V, RectD Box, List<double?> Sizes)> Vertices;
            internal List<(Transition T, List<PointD> Points)> Points;
            internal Dictionary<string, double> Headers;
        }

        public LayoutSnapshot Snapshot() => new LayoutSnapshot
        {
            Vertices = Model.Vertices.Select(v => (v, BoxOf(v), v.Regions.Select(r => r.Size).ToList())).ToList(),
            Points = Model.Transitions.Select(t => (t, t.Points.ToList())).ToList(),
            Headers = new Dictionary<string, double>(_layoutHeader),
        };

        public void Restore(LayoutSnapshot snap)
        {
            foreach (var (v, box, sizes) in snap.Vertices)
            {
                v.X = box.X;
                v.Y = box.Y;
                v.W = box.W;
                v.H = box.H;
                for (int i = 0; i < v.Regions.Count && i < sizes.Count; i++) v.Regions[i].Size = sizes[i];
            }
            foreach (var (t, points) in snap.Points) t.Points = points.ToList();
            _layoutHeader = new Dictionary<string, double>(snap.Headers);
        }

        /// <summary>The vertices in region <paramref name="id"/>, at any depth.</summary>
        private HashSet<string> RegionContents(string id)
        {
            var ids = new HashSet<string>();
            foreach (var v in Model.Vertices)
            {
                if (v.Parent != id) continue;
                ids.Add(v.Id);
                foreach (var d in Index.Descendants(v)) ids.Add(d.Id);
            }
            return ids;
        }

        /// <summary>Bounding box of the vertices directly in region <paramref name="id"/>, or null when it is empty.</summary>
        private RectD? ContentsBox(string id)
        {
            var kids = Model.Vertices.Where(v => v.Parent == id).ToList();
            if (kids.Count == 0) return null;
            var x = kids.Min(v => v.X);
            var y = kids.Min(v => v.Y);
            return new RectD(x, y, kids.Max(v => v.X + v.W) - x, kids.Max(v => v.Y + v.H) - y);
        }

        /// <summary>Moves the vertices <paramref name="ids"/> by <paramref name="dx"/>, <paramref name="dy"/>, with the bend points of the transitions between them.</summary>
        private void ShiftVertices(ISet<string> ids, double dx, double dy)
        {
            if ((dx == 0 && dy == 0) || ids.Count == 0) return;
            foreach (var v in Model.Vertices)
            {
                if (!ids.Contains(v.Id)) continue;
                v.X += dx;
                v.Y += dy;
            }
            foreach (var t in Model.Transitions)
            {
                if (t.Points.Count > 0 && ids.Contains(t.Source) && ids.Contains(t.Target)) t.Points = t.Points.Select(q => new PointD(q.X + dx, q.Y + dy)).ToList();
            }
        }

        /// <summary>Moves the contents of <paramref name="s"/>'s regions <paramref name="from"/>..<paramref name="to"/> (inclusive).</summary>
        private void ShiftRegions(Vertex s, int from, int to, double dx, double dy)
        {
            var ids = new HashSet<string>();
            for (int i = Math.Max(0, from); i <= to && i < s.Regions.Count; i++) ids.UnionWith(RegionContents(s.Regions[i].Id));
            ShiftVertices(ids, dx, dy);
        }

        /// <summary>Keeps the points on the border of <paramref name="s"/> on the edge they were on when its box was <paramref name="old"/>.</summary>
        private void FollowBorder(Vertex s, RectD old)
        {
            foreach (var cp in Model.Vertices)
            {
                if (cp.Parent != s.Id || !Index.IsBorderVertex(cp)) continue;
                var c = cp.Center;
                var d = new[] { Math.Abs(c.X - old.X), Math.Abs(old.Right - c.X), Math.Abs(c.Y - old.Y), Math.Abs(old.Bottom - c.Y) };
                var m = d.Min();
                var p = m == d[0] ? new PointD(s.X, c.Y) : m == d[1] ? new PointD(s.X + s.W, c.Y) : m == d[2] ? new PointD(c.X, s.Y) : new PointD(c.X, s.Y + s.H);
                Geometry.SnapToBorder(cp, s, p);
            }
        }

        /// <summary>Stores the drawn size of each of <paramref name="s"/>'s regions, so that they can change one by one.</summary>
        public void KeepRegionSizes(Vertex s)
        {
            var horizontal = s.RegionLayout == RegionLayout.Horizontal;
            var rects = RectsOf(s);
            for (int i = 0; i < rects.Count; i++) s.Regions[i].Size = horizontal ? rects[i].Rect.W : rects[i].Rect.H;
        }

        /// <summary>
        /// Changes the size of region <paramref name="i"/> of <paramref name="s"/> by <paramref name="d"/> at its far end
        /// (bottom, or right side by side): the state changes with it and the later regions move with their contents.
        /// </summary>
        private void ResizeRegionEnd(Vertex s, int i, double d)
        {
            if (d == 0) return;
            KeepRegionSizes(s);
            s.Regions[i].Size += d;
            if (s.RegionLayout == RegionLayout.Horizontal)
            {
                s.W += d;
                ShiftRegions(s, i + 1, s.Regions.Count - 1, d, 0);
            }
            else
            {
                s.H += d;
                ShiftRegions(s, i + 1, s.Regions.Count - 1, 0, d);
            }
        }

        /// <summary>
        /// Grows region <paramref name="i"/> of <paramref name="s"/> on its sides (each amount >= 0): the state grows on the
        /// same sides, and what lies beyond the region in its state moves with that side.
        /// </summary>
        private void GrowRegion(Vertex s, int i, double left, double right, double top, double bottom)
        {
            var old = BoxOf(s);
            KeepRegionSizes(s);
            if (s.RegionLayout == RegionLayout.Horizontal)
            {
                s.Y -= top;
                s.H += top + bottom;
                if (left > 0)
                {
                    s.X -= left;
                    s.W += left;
                    s.Regions[i].Size += left;
                    ShiftRegions(s, 0, i - 1, -left, 0);
                }
                ResizeRegionEnd(s, i, right);
            }
            else
            {
                s.X -= left;
                s.W += left + right;
                if (top > 0)
                {
                    s.Y -= top;
                    s.H += top;
                    s.Regions[i].Size += top;
                    ShiftRegions(s, 0, i - 1, 0, -top);
                }
                ResizeRegionEnd(s, i, bottom);
            }
            FollowBorder(s, old);
            KeepHeader(s);
        }

        /// <summary>
        /// After a change of <paramref name="s"/>'s header height (its internal activities, or its width rewrapping
        /// them), moves its bottom edge by the difference: its regions keep their sizes and their contents move with
        /// them. Returns whether it changed.
        /// </summary>
        private bool KeepHeader(Vertex s)
        {
            if (s.Regions.Count == 0) return false;
            var h = HeaderOf(s);
            var known = _layoutHeader.TryGetValue(s.Id, out var before);
            _layoutHeader[s.Id] = h;
            if (!known || before == h) return false;
            var old = BoxOf(s);
            s.H += h - before;
            ShiftRegions(s, 0, s.Regions.Count - 1, 0, h - before);
            FollowBorder(s, old);
            return true;
        }

        /// <summary><see cref="KeepHeader"/> for every composite state, growing the states around those that grew.</summary>
        private void KeepHeaders()
        {
            foreach (var s in Model.Vertices.Where(v => v.Regions.Count > 0).OrderByDescending(Index.Depth).ToList())
            {
                var old = BoxOf(s);
                if (KeepHeader(s)) FitInRegion(s, old, false);
            }
        }

        /// <summary>
        /// Grows the region holding <paramref name="v"/> (with its state, and the states around it in turn) so that
        /// <paramref name="v"/> lies inside it with the margin. <paramref name="old"/> is its box before the change, or
        /// null for a new element: where it already came closer to the region's border, that smaller gap is kept.
        /// The growth is a multiple of the grid unless <paramref name="exact"/>.
        /// </summary>
        public void FitInRegion(Vertex v, RectD? old, bool exact)
        {
            if (Index.IsBorderVertex(v)) return;
            var s = RegionOwnerOf(v.Parent);
            // A state in its own regions (a region id used twice in a file edited by hand) would grow forever.
            if (s == null || s == v || Index.IsInside(s, v.Id)) return;
            var i = s.Regions.FindIndex(r => r.Id == v.Parent);
            var R = RectsOf(s)[i].Rect;
            double Gap(double g) => old.HasValue ? Math.Min(FitMargin, g) : FitMargin;
            var o = old ?? default(RectD);
            var gl = Gap(o.X - R.X);
            var gr = Gap(R.Right - o.Right);
            var gt = Gap(o.Y - R.Y);
            var gb = Gap(R.Bottom - o.Bottom);
            double Up(double n) => n <= 1e-6 ? 0 : exact ? n : Math.Ceiling(n / Geometry.Grid - 1e-6) * Geometry.Grid;
            var left = Up(R.X + gl - v.X);
            var right = Up(v.X + v.W + gr - R.Right);
            var top = Up(R.Y + gt - v.Y);
            var bottom = Up(v.Y + v.H + gb - R.Bottom);
            if (left == 0 && right == 0 && top == 0 && bottom == 0) return;
            var before = BoxOf(s);
            GrowRegion(s, i, left, right, top, bottom);
            FitInRegion(s, before, exact);
        }

        /// <summary>
        /// How far each edge of composite state <paramref name="s"/> can move inward without leaving any of its contents
        /// outside their region: the largest left and top, the smallest right and bottom. A gap already smaller than the
        /// margin is kept, and each region keeps at least <see cref="MinRegion"/>.
        /// </summary>
        private (double Left, double Right, double Top, double Bottom) ResizeLimits(Vertex s)
        {
            var rects = RectsOf(s).Select(r => r.Rect).ToList();
            var n = rects.Count;
            var boxes = s.Regions.Select(r => ContentsBox(r.Id)).ToList();
            var all = boxes.Where(b => b.HasValue).Select(b => b.Value).ToList();
            RectD? union = null;
            if (all.Count > 0)
            {
                var ux = all.Min(b => b.X);
                var uy = all.Min(b => b.Y);
                union = new RectD(ux, uy, all.Max(b => b.Right) - ux, all.Max(b => b.Bottom) - uy);
            }
            // The edge at `edge` may come up to `content` minus the margin, or stay where it is when already closer.
            double Lo(double content, double edge) => Math.Max(content - FitMargin, Math.Min(edge, content));
            double Hi(double content, double edge) => Math.Min(content + FitMargin, Math.Max(edge, content));
            var first = rects[0];
            var last = rects[n - 1];
            var header = first.Y - s.Y;
            double left = double.PositiveInfinity, right = double.NegativeInfinity, top, bottom;
            if (s.RegionLayout == RegionLayout.Horizontal)
            {
                left = first.Right - MinRegion;
                if (boxes[0] is RectD b0) left = Math.Min(left, Lo(b0.X, first.X));
                right = last.X + MinRegion;
                if (boxes[n - 1] is RectD bn) right = Math.Max(right, Hi(bn.Right, last.Right));
                top = s.Y + s.H - MinRegion - header;
                bottom = first.Y + MinRegion;
                if (union is RectD u)
                {
                    top = Math.Min(top, Lo(u.Y, first.Y) - header);
                    bottom = Math.Max(bottom, Hi(u.Bottom, s.Y + s.H));
                }
            }
            else
            {
                if (union is RectD u)
                {
                    left = Lo(u.X, s.X);
                    right = Hi(u.Right, s.X + s.W);
                }
                top = first.Bottom - MinRegion - header;
                if (boxes[0] is RectD b0) top = Math.Min(top, Lo(b0.Y, first.Y) - header);
                bottom = last.Y + MinRegion;
                if (boxes[n - 1] is RectD bn) bottom = Math.Max(bottom, Hi(bn.Bottom, last.Bottom));
            }
            return (left, right, top, bottom);
        }

        /// <summary>Smallest size a vertex can be resized to (a composite state's regions add their own limits).</summary>
        public (double W, double H) MinimumSize(Vertex v)
        {
            var bar = v.Type == VertexType.Fork || v.Type == VertexType.Join;
            var minW = bar ? 6 : 40;
            var minH = bar ? 6 : v.Type == VertexType.State ? Geometry.HeaderHeight(Model, v) + (v.Regions.Count > 0 ? 20 : 6) : 30;
            return (minW, minH);
        }

        /// <summary>Keeps the connection points of <paramref name="state"/> on its border after a resize.</summary>
        public void KeepPointsOnBorder(Vertex state)
        {
            foreach (var cp in Model.Vertices)
            {
                if (cp.Parent == state.Id && Index.IsBorderVertex(cp)) Geometry.SnapToBorder(cp, state, cp.Center);
            }
        }

        /// <summary>Starts dragging a resize handle of <paramref name="v"/> or the line after one of its regions: the layout to restart from.</summary>
        public LayoutSnapshot BeginLayoutDrag(Vertex v)
        {
            if (v.Regions.Count > 0) KeepRegionSizes(v);
            return Snapshot();
        }

        /// <summary>
        /// Resizes <paramref name="v"/> from the layout <paramref name="snap"/> (taken with its box <paramref name="x0"/>,
        /// <paramref name="y0"/>, <paramref name="w0"/>, <paramref name="h0"/>) by dragging <paramref name="corner"/> by
        /// <paramref name="dx"/>, <paramref name="dy"/>; snapped to the grid unless <paramref name="exact"/>. A composite
        /// state keeps its contents in their regions; side by side the left edge resizes the first region and stacked
        /// the top edge does; the region holding <paramref name="v"/> grows when it no longer holds it.
        /// </summary>
        public void ResizeFrom(LayoutSnapshot snap, Vertex v, string corner, double x0, double y0, double w0, double h0, double dx, double dy, bool exact)
        {
            Restore(snap);
            var start = BoxOf(v);
            var west = corner.Contains('w');
            var north = corner.Contains('n');
            var n = v.Regions.Count;
            var horizontal = v.RegionLayout == RegionLayout.Horizontal;
            var (minW, _) = MinimumSize(v);
            var lim = n > 0 ? ResizeLimits(v) : ((double, double, double, double)?)null;
            if (west)
            {
                // The right edge stays put.
                var right = x0 + w0;
                v.X = Math.Min(right - minW, exact ? x0 + dx : Geometry.Snap(x0 + dx));
                if (lim.HasValue) v.X = Math.Min(v.X, lim.Value.Item1);
                v.W = right - v.X;
                if (n > 1 && horizontal) v.Regions[0].Size -= v.X - x0;
            }
            else
            {
                v.W = Math.Max(minW, exact ? w0 + dx : Geometry.Snap(v.X + w0 + dx) - v.X);
                if (lim.HasValue) v.W = Math.Max(v.W, lim.Value.Item2 - v.X);
            }
            // After the width: the wrapped text depends on it.
            if (n > 0)
            {
                KeepHeader(v);
                lim = ResizeLimits(v);
            }
            var y1 = v.Y;
            var h1 = v.H;
            var (_, minH) = MinimumSize(v);
            if (north)
            {
                // The bottom edge stays put.
                var bottom = y1 + h1;
                v.Y = Math.Min(bottom - minH, exact ? y0 + dy : Geometry.Snap(y0 + dy));
                if (lim.HasValue) v.Y = Math.Min(v.Y, lim.Value.Item3);
                v.H = bottom - v.Y;
                if (n > 1 && !horizontal) v.Regions[0].Size -= v.Y - y1;
            }
            else
            {
                v.H = Math.Max(minH, exact ? h1 + dy : Geometry.Snap(v.Y + h1 + dy) - v.Y);
                if (lim.HasValue) v.H = Math.Max(v.H, lim.Value.Item4 - v.Y);
            }
            FollowBorder(v, start);
            FitInRegion(v, start, exact);
        }

        /// <summary>
        /// Drags the line after region <paramref name="i"/> of <paramref name="s"/> by <paramref name="delta"/> from the
        /// layout <paramref name="snap"/>: the region resizes (not below its contents or <see cref="MinRegion"/>), its state
        /// with it, and the later regions move with their contents.
        /// </summary>
        public void ResizeRegionFrom(LayoutSnapshot snap, Vertex s, int i, double delta, bool exact)
        {
            Restore(snap);
            var start = BoxOf(s);
            var horizontal = s.RegionLayout == RegionLayout.Horizontal;
            var r = RectsOf(s)[i].Rect;
            var from = horizontal ? r.X : r.Y;
            var end0 = horizontal ? r.Right : r.Bottom;
            var end = end0 + (exact ? delta : Geometry.Snap(delta));
            var min = from + MinRegion;
            if (ContentsBox(s.Regions[i].Id) is RectD c)
            {
                var far = horizontal ? c.Right : c.Bottom;
                min = Math.Max(min, Math.Min(far + FitMargin, Math.Max(end0, far)));
            }
            end = Math.Max(end, min);
            ResizeRegionEnd(s, i, end - end0);
            FollowBorder(s, start);
            KeepHeader(s);
            FitInRegion(s, start, exact);
        }

        /// <summary>
        /// Moves the dragged elements from the layout <paramref name="snap"/>: <paramref name="items"/> (the roots and their
        /// contents) by <paramref name="dx"/>, <paramref name="dy"/> with the bend points of <paramref name="transitions"/>.
        /// A connection point dragged alone stays on its state's border, under <paramref name="p"/>; other roots keep inside
        /// their region, which grows (<paramref name="boxes"/> are their boxes at the start).
        /// </summary>
        public void MoveFrom(LayoutSnapshot snap, IReadOnlyList<(Vertex V, double X0, double Y0)> items,
            IReadOnlyList<(Transition T, List<PointD> Points0)> transitions, IReadOnlyList<Vertex> roots,
            IReadOnlyDictionary<string, RectD> boxes, double dx, double dy, PointD p, bool exact)
        {
            Restore(snap);
            foreach (var (v, x0, y0) in items)
            {
                v.X = x0 + dx;
                v.Y = y0 + dy;
            }
            foreach (var (t, pts0) in transitions) t.Points = pts0.Select(q => new PointD(q.X + dx, q.Y + dy)).ToList();
            var lead = roots.FirstOrDefault();
            if (roots.Count == 1 && Index.IsBorderVertex(lead))
            {
                var s = Index.Vertex(lead.Parent);
                if (s != null) Geometry.SnapToBorder(lead, s, p);
                return;
            }
            foreach (var r in roots) FitInRegion(r, boxes.TryGetValue(r.Id, out var b) ? b : (RectD?)null, exact);
        }

        /// <summary>
        /// Region a moved element is dropped into: the deepest one holding its whole box, when that is its own region
        /// or lies inside it (an element never leaves its region by a drag); null to keep its region.
        /// </summary>
        public RegionRect DropRegionOf(Vertex v, ISet<string> moving) => DropRegionOf(BoxOf(v), v.Parent, moving);

        private RegionRect DropRegionOf(RectD box, string parent, ISet<string> moving)
        {
            var r = Geometry.RegionHolding(Index, box, moving);
            return r != null && r.Id != parent && Geometry.RegionWithin(Index, r.Id, parent) ? r : null;
        }

        /// <summary>Region to highlight while <paramref name="lead"/> is dragged: where it would be dropped, else its own region.</summary>
        public RegionRect DropHighlight(Vertex lead, ISet<string> moving)
        {
            // A region that would get a second initial or history pseudostate isn't offered.
            var r = DropRegionOf(DropBox(lead), lead.Parent, moving);
            if (r != null && RegionProblem(lead.Group.Length > 0 ? GroupMembers(lead.Group) : new List<Vertex> { lead }, r.Id) == null) return r;
            var s = RegionOwnerOf(lead.Parent);
            return s != null ? RectsOf(s).FirstOrDefault(x => x.Id == lead.Parent) : null;
        }

        /// <summary>
        /// Switches <paramref name="s"/> between stacked and side-by-side regions: they share it equally again, any region
        /// too small for its contents grows (with the state), and each region's contents move with it.
        /// </summary>
        public void SetRegionLayout(Vertex s, RegionLayout layout)
        {
            if (s.RegionLayout == layout) return;
            var old = BoxOf(s);
            var before = RectsOf(s).Select(r => r.Rect).ToList();
            // Each region's contents, relative to the region's top-left corner.
            var rel = s.Regions.Select((r, i) => ContentsBox(r.Id) is RectD b ? (Right: b.Right - before[i].X, Bottom: b.Bottom - before[i].Y) : (Right: 0.0, Bottom: 0.0)).ToList();
            var n = before.Count;
            var body = s.H - (before[0].Y - s.Y);
            s.RegionLayout = layout;
            foreach (var r in s.Regions) r.Size = null;
            if (layout == RegionLayout.Horizontal)
            {
                var sizes = rel.Select(c => Math.Max(Math.Max(s.W / n, c.Right + FitMargin), MinRegion)).ToList();
                s.W = sizes.Sum();
                for (int i = 0; i < n; i++) s.Regions[i].Size = sizes[i];
                s.H = HeaderOf(s) + Math.Max(body, rel.Max(c => c.Bottom + FitMargin));
            }
            else
            {
                s.W = Math.Max(s.W, rel.Max(c => c.Right + FitMargin));
                var sizes = rel.Select(c => Math.Max(Math.Max(body / n, c.Bottom + FitMargin), MinRegion)).ToList();
                for (int i = 0; i < n; i++) s.Regions[i].Size = sizes[i];
                s.H = HeaderOf(s) + sizes.Sum();
            }
            _layoutHeader[s.Id] = HeaderOf(s);
            var after = RectsOf(s).Select(r => r.Rect).ToList();
            for (int i = 0; i < n; i++) ShiftVertices(RegionContents(s.Regions[i].Id), after[i].X - before[i].X, after[i].Y - before[i].Y);
            FollowBorder(s, old);
            FitInRegion(s, old, false);
            Commit();
        }

        /// <summary>Warnings for elements whose boxes overlap, other than a state and what it contains; comments don't count.</summary>
        public List<Issue> OverlapIssues()
        {
            var output = new List<Issue>();
            var vs = Model.Vertices.Where(v => v.Type != VertexType.Comment).ToList();
            string Describe(Vertex v) => Format.Shown(v.Name).Length > 0 ? $"'{v.Name}'" : $"a {v.Type.Title().ToLowerInvariant()}";
            for (int i = 0; i < vs.Count; i++)
            {
                var a = vs[i];
                for (int j = i + 1; j < vs.Count; j++)
                {
                    var b = vs[j];
                    if (!(a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H)) continue;
                    if (Index.IsInside(a, b.Id) || Index.IsInside(b, a.Id)) continue;
                    output.Add(new Issue(a.Id, Severity.Warning, $"Overlaps {Describe(b)}."));
                    output.Add(new Issue(b.Id, Severity.Warning, $"Overlaps {Describe(a)}."));
                }
            }
            return output;
        }

        /// <summary>The selected elements (without a selected ancestor) and their groups, when they all lie in a composite state's region.</summary>
        private List<Vertex> LeavingElements()
        {
            var roots = WithGroupMates(SelectionRoots());
            if (roots.Count == 0 || !roots.All(v => !Index.IsBorderVertex(v) && RegionOwnerOf(v.Parent) != null)) return new List<Vertex>();
            // Not when a region would get a second initial or history pseudostate.
            var into = roots.GroupBy(v => RegionOwnerOf(v.Parent).Parent);
            return into.Any(g => RegionProblem(g.ToList(), g.Key) != null) ? new List<Vertex>() : roots;
        }

        public bool CanLeaveParent => LeavingElements().Count > 0;

        /// <summary>Moves the selected elements up one level, out of their composite state, without moving them on the diagram.</summary>
        public void LeaveParent()
        {
            var roots = LeavingElements();
            if (roots.Count == 0) return;
            var problem = MoveProblem(roots.ToDictionary(v => v, v => RegionOwnerOf(v.Parent).Parent));
            if (problem != null)
            {
                Say(problem);
                return;
            }
            foreach (var v in roots) v.Parent = RegionOwnerOf(v.Parent).Parent;
            Commit();
        }

        /// <summary>
        /// Aligns the selected elements (without a selected ancestor) with <paramref name="anchorId"/>: on its
        /// horizontal center line when <paramref name="horizontally"/>, else on its vertical one. Elements on a
        /// state's border don't align. Each element moves with its contents and stays in its region; the enclosing
        /// composite states grow so that their regions still hold their elements. An element that is the only
        /// selected member of its group moves the whole group, unless the anchor is in that group: selected members
        /// of one group are aligned within it. Returns false, changing nothing, when fewer than two elements are
        /// selected or when elements of different regions of one state would overlap along its region layout.
        /// </summary>
        public bool Align(string anchorId, bool horizontally)
        {
            var items = Alignable();
            var clicked = Index.Vertex(anchorId);
            if (clicked == null) return false;
            var anchor = Index.Ancestors(clicked).LastOrDefault(a => Selection.Contains(a.Id)) ?? clicked;
            if (items.Count < 2 || !items.Contains(anchor)) return false;

            var snap = Snapshot();
            var moved = new List<(Vertex V, RectD Old)>();
            var roots = SelectionRoots();
            foreach (var v in items)
            {
                var dx = horizontally ? 0 : anchor.CenterX - v.CenterX;
                var dy = horizontally ? anchor.CenterY - v.CenterY : 0;
                if (dx == 0 && dy == 0) continue;
                // A group follows its only selected member, unless the anchor is in it: aligning several members of a
                // group, or members with the anchor's group, moves just them.
                var mates = v.Group.Length > 0 && v.Group != anchor.Group && roots.Count(x => x.Group == v.Group) == 1
                    ? GroupMembers(v.Group).Where(m => m != v).ToList()
                    : new List<Vertex>();
                var ids = new HashSet<string>();
                foreach (var x in new[] { v }.Concat(mates))
                {
                    moved.Add((x, BoxOf(x)));
                    ids.Add(x.Id);
                    foreach (var d in Index.Descendants(x)) ids.Add(d.Id);
                }
                ShiftVertices(ids, dx, dy);
            }
            if (moved.Count == 0) return false;

            // Innermost first: a state that grows may no longer fit in its own region.
            foreach (var (v, old) in moved.OrderByDescending(m => Index.Depth(m.V)).ToList()) FitInRegion(v, old, true);
            double Along(Vertex v) => horizontally ? v.CenterY : v.CenterX;
            var off = items.FirstOrDefault(v => Math.Abs(Along(v) - Along(anchor)) > 0.5);
            if (off != null)
            {
                // Growing one region moved the others: elements in different regions of one state can't line up.
                Restore(snap);
                var shared = Index.Ancestors(off).FirstOrDefault(a => Index.IsInside(anchor, a.Id));
                Say($"The elements cannot be aligned: they would leave their regions of '{shared?.Name ?? ""}'.");
                return false;
            }
            Commit();
            return true;
        }

        /// <summary>The selected elements (without a selected ancestor) that Align moves: all but those on a state's border.</summary>
        public List<Vertex> Alignable() => SelectionRoots().Where(v => !Index.IsBorderVertex(v)).ToList();

        /// <summary>Selected elements without a selected ancestor, which lead a move.</summary>
        public List<Vertex> SelectionRoots() =>
            Selection.Select(Index.Vertex).Where(v => v != null && !Index.Ancestors(v).Any(a => Selection.Contains(a.Id))).ToList();

        /// <summary>After a move: re-parents the moved elements into the region (or state border) they were dropped on.</summary>
        public void DropMoved(IEnumerable<Vertex> roots, ISet<string> moving)
        {
            Reindex();
            var list = roots.ToList();
            foreach (var v in list)
            {
                if (Index.IsBorderVertex(v)) continue;
                if (v.Group.Length > 0)
                {
                    // A group drops as a whole: into the region that holds all its members, or nowhere.
                    if (v != list.First(r => r.Group == v.Group)) continue;
                    var gr = DropRegionOf(DropBox(v), v.Parent, moving);
                    if (gr != null && RegionProblem(GroupMembers(v.Group), gr.Id) == null)
                    {
                        var problem = MoveProblem(GroupMembers(v.Group).ToDictionary(m => m, m => gr.Id));
                        if (problem != null) Say(problem);
                        else foreach (var m in GroupMembers(v.Group)) m.Parent = gr.Id;
                    }
                    continue;
                }
                if (v.Type == VertexType.EntryPoint || v.Type == VertexType.ExitPoint)
                {
                    // A machine-level point dropped on a state becomes that state's point; elsewhere it stays top-level.
                    var s = Geometry.StateAt(Index, v.Center, moving);
                    if (s != null && s.Submachine.Length == 0)
                    {
                        v.Parent = s.Id;
                        Geometry.SnapToBorder(v, s, v.Center);
                    }
                    else
                    {
                        v.Parent = RootRegion;
                    }
                    continue;
                }
                var r = DropRegionOf(v, moving);
                if (r != null && RegionProblem(new[] { v }, r.Id) == null)
                {
                    var problem = r.Id != v.Parent ? MoveProblem(new Dictionary<Vertex, string> { [v] = r.Id }) : null;
                    if (problem != null) Say(problem);
                    else v.Parent = r.Id;
                }
            }
            Commit();
        }

        // ---------------------------------------------------------------- groups

        /// <summary>Members of group <paramref name="id"/>, in file order.</summary>
        public List<Vertex> GroupMembers(string id) =>
            string.IsNullOrEmpty(id) ? new List<Vertex>() : Model.Vertices.Where(v => v.Group == id).ToList();

        /// <summary><paramref name="vs"/> with the other members of their groups, each once.</summary>
        public List<Vertex> WithGroupMates(IEnumerable<Vertex> vs)
        {
            var list = vs.ToList();
            var ids = new HashSet<string>(list.Select(v => v.Id));
            foreach (var v in list.ToList())
            {
                foreach (var m in GroupMembers(v.Group))
                {
                    if (ids.Add(m.Id)) list.Add(m);
                }
            }
            return list;
        }

        /// <summary>Box around <paramref name="vs"/>, or null when there are none.</summary>
        public static RectD? UnionBox(IReadOnlyCollection<Vertex> vs)
        {
            if (vs.Count == 0) return null;
            var x = vs.Min(v => v.X);
            var y = vs.Min(v => v.Y);
            return new RectD(x, y, vs.Max(v => v.X + v.W) - x, vs.Max(v => v.Y + v.H) - y);
        }

        /// <summary>The box a moved element drops by: with a group, the box around all its members.</summary>
        public RectD DropBox(Vertex v) => (v.Group.Length > 0 ? UnionBox(GroupMembers(v.Group)) : null) ?? BoxOf(v);

        /// <summary>
        /// The elements a Group makes one group of: the selected ones and their groups' other members, when there
        /// are at least two, in one region, none on a state's border, and they aren't already one group.
        /// </summary>
        private List<Vertex> Groupable()
        {
            var vs = WithGroupMates(SelectionRoots());
            if (vs.Count < 2 || vs.Any(v => Index.IsBorderVertex(v) || v.Parent != vs[0].Parent)) return new List<Vertex>();
            return vs[0].Group.Length > 0 && vs.All(v => v.Group == vs[0].Group) ? new List<Vertex>() : vs;
        }

        public bool CanGroup => Groupable().Count > 0;

        public bool CanUngroup => Selection.Any(id => Index.Vertex(id)?.Group.Length > 0);

        public void Group()
        {
            var vs = Groupable();
            if (vs.Count == 0) return;
            var id = NewId("g");
            foreach (var v in vs) v.Group = id;
            Commit();
        }

        /// <summary>Dissolves the groups of the selected elements.</summary>
        public void Ungroup()
        {
            var ids = new HashSet<string>(Selection.Select(id => Index.Vertex(id)?.Group ?? "").Where(g => g.Length > 0));
            if (ids.Count == 0) return;
            foreach (var v in Model.Vertices)
            {
                if (ids.Contains(v.Group)) v.Group = "";
            }
            Commit();
        }

        /// <summary>G: ungroups the selection when an element of it is in a group, groups it otherwise.</summary>
        public void ToggleGroup()
        {
            if (CanUngroup) Ungroup();
            else if (CanGroup) Group();
            else Say("Select two or more elements in the same region to group them.");
        }

        // ---------------------------------------------------------------- clipboard

        /// <summary>The selected elements with everything they contain and the transitions between them.</summary>
        public ClipboardFragment CollectSelection()
        {
            var ids = new HashSet<string>();
            foreach (var id in Selection)
            {
                var v = Index.Vertex(id);
                if (v == null) continue;
                ids.Add(id);
                foreach (var d in Index.Descendants(v)) ids.Add(d.Id);
            }
            if (ids.Count == 0) return null;
            return new ClipboardFragment
            {
                Vertices = Model.Vertices.Where(v => ids.Contains(v.Id)).Select(v => v.Clone()).ToList(),
                Transitions = Model.Transitions.Where(t => ids.Contains(t.Source) && ids.Contains(t.Target)).Select(t => t.Clone()).ToList(),
            };
        }

        /// <summary>Copying starts a new series of paste offsets.</summary>
        public void ResetPasteOffset() => _pasteCount = 0;

        /// <summary>
        /// Adds a copy of <paramref name="data"/>. Without <paramref name="at"/> (keyboard paste, duplicate), each element
        /// goes into its original's region when there is one, offset further at each repeat; with <paramref name="at"/>
        /// (context menu), the copy's top-left corner goes there, into the region under it. Regions grow to hold the copy.
        /// </summary>
        public void Paste(ClipboardFragment data, PointD? at = null)
        {
            if (data == null || data.Vertices.Count == 0) return;
            Reindex();
            // A connection point reference whose state is neither copied nor in this diagram is left out, with its transitions.
            var copied = new HashSet<string>(data.Vertices.Select(v => v.Id));
            var vertices = data.Vertices
                .Where(v => v.Type != VertexType.ConnectionPointRef || copied.Contains(v.Parent) || Index.Vertex(v.Parent) != null)
                .ToList();
            if (vertices.Count == 0) return;
            var map = new Dictionary<string, string>();
            foreach (var v in vertices)
            {
                map[v.Id] = NewId("v");
                foreach (var r in v.Regions) map[r.Id] = NewId("r");
            }
            // Parents copied in a cycle (crafted clipboard text): nothing would be a root.
            if (!vertices.Any(v => !map.ContainsKey(v.Parent))) return;
            // Before the comments, whose anchors may be copied transitions.
            foreach (var t in data.Transitions)
            {
                if (map.ContainsKey(t.Source) && map.ContainsKey(t.Target)) map[t.Id] = NewId("t");
            }
            double offX, offY;
            RegionRect target = null;
            if (at is PointD point)
            {
                var roots = vertices.Where(v => !map.ContainsKey(v.Parent)).ToList();
                // Parents that are the ids of copied transitions (crafted clipboard text): no root to place.
                if (roots.Count == 0) return;
                offX = Geometry.Snap(point.X) - roots.Min(v => v.X);
                offY = Geometry.Snap(point.Y) - roots.Min(v => v.Y);
                target = Geometry.RegionAt(Index, point, new HashSet<string>());
            }
            else
            {
                _pasteCount++;
                offX = offY = 20 * _pasteCount;
            }
            var added = new List<Vertex>();
            var groups = new Dictionary<string, string>();
            foreach (var src in vertices)
            {
                var v = src.Clone();
                v.Id = map[src.Id];
                // A copied group is a new group; a lone copied member belongs to none (see FsmModel.NormalizeGroups).
                if (v.Group.Length > 0)
                {
                    if (!groups.ContainsKey(v.Group)) groups[v.Group] = NewId("g");
                    v.Group = groups[v.Group];
                }
                v.X += offX;
                v.Y += offY;
                // Names are unique: a copy takes the next free one (Idle2); a generated one is given again when saved.
                string Fresh(string n) => n.Length == 0 || Format.IsGenerated(n) ? "" : UniqueName(n);
                if (IsNamed(v.Type)) v.Name = Fresh(v.Name);
                v.Regions = v.Regions.Select(r => new Region { Id = map[r.Id], Name = Fresh(r.Name), Size = r.Size }).ToList();
                if (map.TryGetValue(v.Parent, out var parent))
                {
                    v.Parent = parent;
                }
                else if (Index.IsBorderVertex(v))
                {
                    // Pasted without its state: on that state's border when it still exists.
                    var state = Index.Vertex(v.Parent);
                    if (state == null) continue;
                    Geometry.SnapToBorder(v, state, v.Center);
                }
                else if (at.HasValue && v.Type != VertexType.EntryPoint && v.Type != VertexType.ExitPoint)
                {
                    v.Parent = target != null ? target.Id : RootRegion;
                }
                else if (at.HasValue || !Index.IsRegion(v.Parent))
                {
                    v.Parent = RootRegion;
                }
                // A region has one initial, one shallow and one deep history pseudostate at most: a copy that would be a second is left out.
                if (parent == null && RegionProblem(new[] { v }, v.Parent) != null)
                {
                    map.Remove(src.Id);
                    continue;
                }
                Model.Vertices.Add(v);
                added.Add(v);
            }
            if (added.Count == 0) return;
            foreach (var src in data.Transitions)
            {
                if (!map.ContainsKey(src.Source) || !map.ContainsKey(src.Target))
                {
                    map.Remove(src.Id);
                    continue;
                }
                var t = src.Clone();
                t.Id = map[src.Id];
                t.Source = map[src.Source];
                t.Target = map[src.Target];
                t.Points = t.Points.Select(p => new PointD(p.X + offX, p.Y + offY)).ToList();
                Model.Transitions.Add(t);
            }
            foreach (var v in added) v.Anchors = v.Anchors.Where(map.ContainsKey).Select(a => map[a]).ToList();
            Reindex();
            var addedIds = new HashSet<string>(added.Select(v => v.Id));
            var pastedRoots = added.Where(v => !Index.Ancestors(v).Any(a => addedIds.Contains(a.Id))).ToList();
            foreach (var v in pastedRoots) FitInRegion(v, null, false);
            Selection = new HashSet<string>(pastedRoots.Select(v => v.Id));
            Commit();
        }
    }
}
