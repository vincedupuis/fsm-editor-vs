using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FsmEditor.Core
{
    /// <summary>The text shown on transitions and in state compartments, and parsing it back.</summary>
    public static class Labels
    {
        /// <summary><c>t1, t2 [guard] / action</c>, or <c>[pre] t / [post]</c> for protocol machines.</summary>
        public static string TransitionLabel(FsmModel model, Transition t)
        {
            var trig = string.Join(", ", t.Triggers);
            string s;
            if (model.Kind == MachineKind.Protocol)
            {
                s = "";
                if (t.Precondition.Length > 0) s += $"[{t.Precondition}] ";
                s += trig;
                if (t.Postcondition.Length > 0) s += $" / [{t.Postcondition}]";
                return JsWhitespace.Trim(s);
            }
            s = trig;
            if (t.Guard.Length > 0) s += $" [{t.Guard}]";
            if (t.Action.Length > 0) s += $" / {t.Action}";
            return JsWhitespace.Trim(s);
        }

        /// <summary>The label as stacked lines: events, <c>[guard]</c>, <c>/ action</c> (protocol: <c>[pre]</c>, event, <c>/ [post]</c>).</summary>
        public static List<string> TransitionLabelLines(FsmModel model, Transition t) =>
            TransitionLabelItems(model, t).Select(l => l.Text).ToList();

        /// <summary><see cref="TransitionLabelLines"/> with the item key (<see cref="ElementColors.ItemKeys"/>) each line shows.</summary>
        public static List<(string Key, string Text)> TransitionLabelItems(FsmModel model, Transition t)
        {
            var trig = string.Join(", ", t.Triggers);
            var lines = model.Kind == MachineKind.Protocol
                ? new[] { ("precondition", t.Precondition.Length > 0 ? $"[{t.Precondition}]" : ""), ("triggers", trig), ("postcondition", t.Postcondition.Length > 0 ? $"/ [{t.Postcondition}]" : "") }
                : new[] { ("triggers", trig), ("guard", t.Guard.Length > 0 ? $"[{t.Guard}]" : ""), ("action", t.Action.Length > 0 ? $"/ {t.Action}" : "") };
            return lines.Where(l => l.Item2.Length > 0).ToList();
        }

        private static Vertex Target(FsmModel model, Transition t) => model.Vertices.FirstOrDefault(v => v.Id == t.Target);

        /// <summary>The diagram's title: the machine's name, followed by the keyword «protocol» for a protocol state machine (UML 14.4.4.1).</summary>
        public static string Title(FsmModel m) => (m.Name.Length > 0 ? m.Name : "State machine") + (m.Kind == MachineKind.Protocol ? " «protocol»" : "");

        /// <summary>The title of state <paramref name="v"/>: its name, followed by its submachine's, or, for the top state, by the keyword of a protocol state machine.</summary>
        public static string StateTitle(FsmModel m, Vertex v, Func<string, string> machineLabel) =>
            Format.Shown(v.Name) + (v.Submachine.Length > 0 ? " : " + machineLabel(v.Submachine) : v.IsTop && m.Kind == MachineKind.Protocol ? " «protocol»" : "");

        /// <summary>May transitions leaving <paramref name="source"/> use the [else] guard? They are branches: of a choice, a junction, an exit point or an exit reference.</summary>
        public static bool AllowsElse(Vertex source) =>
            source != null && (source.Type == VertexType.Choice || source.Type == VertexType.Junction || source.Type == VertexType.ExitPoint
                || (source.Type == VertexType.ConnectionPointRef && source.PointKind == PointKind.Exit));

        // JavaScript's \s spelled out (see JsWhitespace), and \z for its $.
        private const string Ws = JsWhitespace.Class;
        private static readonly Regex ProtocolLabel = new Regex($@"^{Ws}*(?:\[([^\]]*)\])?([^/]*?){Ws}*(?:/{Ws}*\[([^\]]*)\])?{Ws}*\z");
        private static readonly Regex TrailingGuard = new Regex($@"\[([^\]]*)\]{Ws}*\z");

        /// <summary>
        /// Parses a transition label into <paramref name="t"/>. Returns an error
        /// message and leaves <paramref name="t"/> untouched when any part breaks the grammar.
        /// </summary>
        public static string ApplyLabel(FsmModel model, Transition t, string text, Vertex source)
        {
            text = text ?? "";
            if (model.Kind == MachineKind.Protocol)
            {
                var m = ProtocolLabel.Match(text);
                if (!m.Success) return "Write the label as [precondition] event / [postcondition].";
                // A protocol transition's precondition is its guard: `else` on a choice's or junction's branch.
                var pre = AllowsElse(source) ? Expressions.CheckGuard(m.Groups[1].Value, true) : Expressions.CheckCondition(m.Groups[1].Value);
                if (!pre.Ok) return $"Precondition: {pre.Error}";
                var ptrig = Expressions.CheckList(m.Groups[2].Value, Expressions.CheckTrigger);
                if (!ptrig.Ok) return $"Trigger: {ptrig.Error}";
                var post = Expressions.CheckCondition(m.Groups[3].Value);
                if (!post.Ok) return $"Postcondition: {post.Error}";
                if (DiagramSession.IsStart(source) && (pre.Value.Length > 0 || ptrig.Value.Count > 0 || post.Value.Length > 0)) return DiagramSession.StartOnly(source);
                if (ptrig.Value.Count > 0 && !DiagramSession.TakesTriggers(source, Target(model, t))) return DiagramSession.NoTriggers;
                if (pre.Value.Length > 0 && !DiagramSession.TakesGuard(source, Target(model, t))) return DiagramSession.NoGuard(model);
                if (pre.Value == "else" && DiagramSession.ElseTaken(model, source, t)) return DiagramSession.ElseTakenMessage(source);
                t.Precondition = pre.Value;
                t.Triggers = ptrig.Value;
                t.Postcondition = post.Value;
                return null;
            }
            var slash = IndexOutsideBrackets(text, '/');
            var head = slash >= 0 ? text.Substring(0, slash) : text;
            var g = TrailingGuard.Match(head);
            var trig = Expressions.CheckList(g.Success ? head.Substring(0, g.Index) : head, Expressions.CheckTrigger);
            if (!trig.Ok) return $"Trigger: {trig.Error}";
            var guard = Expressions.CheckGuard(g.Success ? g.Groups[1].Value : "", AllowsElse(source));
            if (!guard.Ok) return $"Guard: {guard.Error}";
            var action = Expressions.CheckActions(slash >= 0 ? text.Substring(slash + 1) : "");
            if (!action.Ok) return $"Action: {action.Error}";
            if (DiagramSession.IsStart(source) && (trig.Value.Count > 0 || guard.Value.Length > 0)) return DiagramSession.StartOnly(source);
            if (trig.Value.Count > 0 && !DiagramSession.TakesTriggers(source, Target(model, t))) return DiagramSession.NoTriggers;
            if (guard.Value.Length > 0 && !DiagramSession.TakesGuard(source, Target(model, t))) return DiagramSession.NoGuard(model);
            if (guard.Value == "else" && DiagramSession.ElseTaken(model, source, t)) return DiagramSession.ElseTakenMessage(source);
            t.Triggers = trig.Value;
            t.Guard = guard.Value;
            t.Action = action.Value;
            return null;
        }

        private static int IndexOutsideBrackets(string s, char ch)
        {
            int depth = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '[') depth++;
                else if (s[i] == ']') depth = depth > 0 ? depth - 1 : 0;
                else if (s[i] == ch && depth == 0) return i;
            }
            return -1;
        }

        public static IEnumerable<Transition> InternalTransitions(FsmModel model, Vertex v) =>
            model.Transitions.Where(t => t.Kind == TransitionKind.Internal && t.Source == v.Id && t.Target == v.Id);

        /// <summary>Lines of the internal activities compartment of a state.</summary>
        public static List<string> ActivityLines(FsmModel model, Vertex v) => ActivityItems(model, v).Select(l => l.Text).ToList();

        /// <summary><see cref="ActivityLines"/> with the color each line is drawn in (null: the default).</summary>
        public static List<(string Text, string Color)> ActivityItems(FsmModel model, Vertex v)
        {
            var output = new List<(string, string)>();
            void Add(string text, string key) => output.Add((text, ElementColors.Item(v.Color, v.ItemColors, key)));
            if (v.Entry.Length > 0) Add($"entry / {v.Entry}", "entry");
            if (v.Exit.Length > 0) Add($"exit / {v.Exit}", "exit");
            if (v.DoActivity.Length > 0) Add($"do / {v.DoActivity}", "doActivity");
            foreach (var d in v.Deferrable) Add($"{d} / defer", "deferrable");
            foreach (var t in InternalTransitions(model, v))
            {
                var label = TransitionLabel(model, t);
                output.Add((label.Length > 0 ? label : "(internal)", ElementColors.Of(t.Color) ?? ElementColors.Of(v.Color)));
            }
            return output;
        }
    }
}
