using System;
using System.Collections.Generic;
using System.Linq;

namespace FsmEditor.Core
{
    public enum Severity { Error, Warning, Info }

    public sealed class Issue
    {
        public Issue(string id, Severity severity, string message)
        {
            Id = id;
            Severity = severity;
            Message = message;
        }

        /// <summary>Id of the offending vertex, transition or region ("" for the machine itself).</summary>
        public string Id { get; }
        public Severity Severity { get; }
        public string Message { get; }

        public override string ToString() => $"{Severity.ToString().ToLowerInvariant()} {Id}: {Message}";
    }

    /// <summary>
    /// The UML 2.5.1 well-formedness rules that apply to state machines, names and references, the text grammar and
    /// reachability: fsm-cli's rules and messages, run by fsm-editor-common (<see cref="Common"/>).
    /// </summary>
    public static class Validation
    {
        public static List<Issue> Validate(FsmModel model, IReadOnlyDictionary<string, SubmachineInfo> submachines = null)
        {
            var r = (List<object>)Common.Call("validate", Common.Args(("model", ModelJson.Write(model)), ("submachines", SubmachinesJson(submachines))));
            return r.OfType<Dictionary<string, object>>().Select(i => new Issue(
                ModelJson.Str(i, "id"),
                ModelJson.Str(i, "severity") == "error" ? Severity.Error : ModelJson.Str(i, "severity") == "warning" ? Severity.Warning : Severity.Info,
                ModelJson.Str(i, "message"))).ToList();
        }

        /// <summary>
        /// What entering <paramref name="model"/> leads to at once: whether it may finish, and through which exit points
        /// it may leave, without waiting for an event (by default, and through each entry point). Given the summaries of
        /// its submachines (as for <see cref="Validate"/>), it sees into them.
        /// </summary>
        public static MachineAtOnce AtOnceOf(FsmModel model, IReadOnlyDictionary<string, SubmachineInfo> submachines = null)
        {
            var r = (Dictionary<string, object>)Common.Call("atOnce", Common.Args(("model", ModelJson.Write(model)), ("submachines", SubmachinesJson(submachines))));
            AtOnce One(object o)
            {
                var d = o as Dictionary<string, object>;
                return new AtOnce { Finishes = d != null && d.TryGetValue("finishes", out var f) && f is bool b && b, Exits = ModelJson.Strings(d, "exits") };
            }
            var points = r.TryGetValue("points", out var p) && p is Dictionary<string, object> ps ? ps : new Dictionary<string, object>();
            return new MachineAtOnce { Default = One(r.TryGetValue("default", out var d0) ? d0 : null), Points = points.ToDictionary(kv => kv.Key, kv => One(kv.Value)) };
        }

        private static string SubmachinesJson(IReadOnlyDictionary<string, SubmachineInfo> submachines) =>
            "{" + string.Join(",", (submachines ?? new Dictionary<string, SubmachineInfo>()).Select(kv =>
                ClipboardJson.Quote(kv.Key) + ":" + Common.Args(
                    ("found", kv.Value.Found ? "true" : "false"),
                    ("name", Common.Str(kv.Value.Name ?? "")),
                    ("defaultEntry", kv.Value.DefaultEntry ? "true" : "false"),
                    ("atOnce", AtOnceJson(kv.Value.AtOnce)),
                    ("recursive", kv.Value.Recursive ? "true" : "false"),
                    ("points", "[" + string.Join(",", kv.Value.Points.Select(p => Common.Args(
                        ("id", Common.Str(p.Id)), ("name", Common.Str(p.Name)), ("kind", Common.Str(p.Kind == PointKind.Exit ? "exit" : "entry"))))) + "]")))) + "}";

        private static string AtOnceJson(MachineAtOnce a)
        {
            a = a ?? new MachineAtOnce();
            string One(AtOnce x) => Common.Args(("finishes", x.Finishes ? "true" : "false"), ("exits", "[" + string.Join(",", x.Exits.Select(Common.Str)) + "]"));
            return Common.Args(("default", One(a.Default)), ("points", "{" + string.Join(",", a.Points.Select(kv => ClipboardJson.Quote(kv.Key) + ":" + One(kv.Value))) + "}"));
        }
    }
}
