using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FsmEditor.Core
{
    /// <summary>Name and connection points of the machine in a file.</summary>
    public sealed class MachineSummary
    {
        public string Name { get; set; } = "";
        public List<ConnectionPointInfo> Points { get; set; } = new List<ConnectionPointInfo>();
        /// <summary>It can be started by default (<see cref="FsmModel.HasDefaultEntry"/>).</summary>
        public bool DefaultEntry { get; set; } = true;
        /// <summary>The machine, for what entering it leads to at once (<see cref="SubmachineResolver.Summaries"/>).</summary>
        public FsmModel Model { get; set; } = new FsmModel();

        public static MachineSummary Of(FsmModel m) => new MachineSummary { Name = m.Name, Points = m.MachineConnectionPoints(), DefaultEntry = m.HasDefaultEntry(), Model = m };

        /// <summary>
        /// The summary of a file's text, or null when it isn't a readable state machine. An old file's (XMI) are its
        /// names once converted, which the references of a converted file use.
        /// </summary>
        public static MachineSummary TryRead(string text)
        {
            if (Format.IsOldFormat(text))
            {
                var converted = Conversion.ConvertGroup(new[] { new ConvertInput("/x.fsm", text) })[0];
                return converted.Error != null ? null : Of(converted.Model);
            }
            // Names and points only: no layout to apply.
            var read = Format.ReadModel(text);
            return read.Failed ? null : Of(read.Model);
        }
    }

    /// <summary>
    /// How state machine files reference each other: submachine states hold the path of the other file, relative to
    /// the referencing one (<c>sub/Payment.fsm</c>). Files of earlier versions hold an XMI href, encoded and with the
    /// machine's id (<c>sub/Payment.fsm#sm</c>).
    /// </summary>
    public static class Hrefs
    {
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>
        /// Like JavaScript's decodeURI, for the submachine hrefs of old files: decodes <c>%XX</c> escapes (UTF-8),
        /// except those of reserved characters (<c>;/:@&amp;=+$,</c>; unlike decodeURI, <c>%23</c> and <c>%3F</c> give
        /// <c>#</c> and <c>?</c>, as earlier versions wrote them in file names), and keeps malformed ones as they are.
        /// </summary>
        public static string DecodeUri(string s)
        {
            if (s.IndexOf('%') < 0) return s;
            int At(int i) =>
                i + 2 < s.Length && s[i] == '%' && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2])
                    ? Convert.ToInt32(s.Substring(i + 1, 2), 16)
                    : -1;
            var sb = new StringBuilder();
            var i = 0;
            while (i < s.Length)
            {
                var b = At(i);
                if (b >= 0)
                {
                    var len = b < 0x80 ? 1 : b >= 0xC0 && b <= 0xDF ? 2 : b >= 0xE0 && b <= 0xEF ? 3 : b >= 0xF0 && b <= 0xF7 ? 4 : 0;
                    var run = new List<byte> { (byte)b };
                    var j = i + 3;
                    while (run.Count < len && At(j) >= 0)
                    {
                        run.Add((byte)At(j));
                        j += 3;
                    }
                    string text = null;
                    if (run.Count == len)
                    {
                        try
                        {
                            text = StrictUtf8.GetString(run.ToArray());
                        }
                        catch (DecoderFallbackException)
                        {
                            text = null;
                        }
                    }
                    if (text != null)
                    {
                        sb.Append(len == 1 && ";/:@&=+$,".IndexOf(text[0]) >= 0 ? s.Substring(i, j - i) : text);
                        i = j;
                        continue;
                    }
                }
                sb.Append(s[i]);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>Relative path with <c>/</c> separators from directory <paramref name="fromDir"/> to <paramref name="to"/>.</summary>
        public static string Relative(string fromDir, string to) => RelativeOfFull(Path.GetFullPath(fromDir), Path.GetFullPath(to));

        /// <summary>
        /// <see cref="Relative"/> of two full paths, computed as the VS Code edition does on the paths of their file
        /// URIs: a drive is the first segment (<c>d:</c>, lower case) and a UNC server is not a segment. So a file on
        /// another drive is reached by climbing to the root, <c>../../e:/models/M.fsm</c>, which
        /// <see cref="JoinFull"/> resolves.
        /// </summary>
        public static string RelativeOfFull(string fromDir, string to)
        {
            var a = UriPath(fromDir).Segments;
            var b = UriPath(to).Segments;
            int i = 0;
            while (i < a.Count && i < b.Count && string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) i++;
            return string.Join("/", Enumerable.Repeat("..", a.Count - i).Concat(b.Skip(i)));
        }

        /// <summary>
        /// Full directory <paramref name="dir"/> joined with the relative path <paramref name="relative"/>, as VS Code
        /// joins file URI paths: <c>..</c> stops at the root, and a drive segment met there (<c>../../e:/M.fsm</c>)
        /// starts that drive.
        /// </summary>
        public static string JoinFull(string dir, string relative)
        {
            var (server, segments, windows) = UriPath(dir);
            foreach (var s in relative.Split(windows ? new[] { '/', '\\' } : new[] { '/' }))
            {
                if (s.Length == 0 || s == ".") continue;
                if (s == "..")
                {
                    if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                }
                else segments.Add(s);
            }
            if (server != null) return @"\\" + server + @"\" + string.Join(@"\", segments);
            if (segments.Count > 0 && IsDrive(segments[0])) return segments[0].ToUpperInvariant() + @"\" + string.Join(@"\", segments.Skip(1));
            return windows ? @"\" + string.Join(@"\", segments) : "/" + string.Join("/", segments);
        }

        private static bool IsDrive(string s) => s.Length == 2 && s[1] == ':' && (s[0] >= 'A' && s[0] <= 'Z' || s[0] >= 'a' && s[0] <= 'z');

        /// <summary>A full path as a file URI path: the UNC server (null for none), and the segments, the first one a lower-case drive.</summary>
        private static (string Server, List<string> Segments, bool Windows) UriPath(string full)
        {
            var unc = full.StartsWith(@"\\", StringComparison.Ordinal);
            var windows = unc || full.Length >= 2 && IsDrive(full.Substring(0, 2));
            var segments = (unc ? full.Substring(2) : full).Split(windows ? new[] { '/', '\\' } : new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            string server = null;
            if (unc && segments.Count > 0)
            {
                server = segments[0];
                segments.RemoveAt(0);
            }
            else if (windows && segments.Count > 0) segments[0] = segments[0].ToLowerInvariant();
            return (server, segments, windows);
        }

        /// <summary>The path of <paramref name="targetFile"/> as a submachine state of <paramref name="documentFile"/> holds it.</summary>
        public static string For(string documentFile, string targetFile) => Relative(Path.GetDirectoryName(documentFile), targetFile);

        /// <summary>The full path of a submachine path of <paramref name="documentFile"/>.</summary>
        public static string ResolvePath(string documentFile, string path) =>
            Path.GetFullPath(JoinFull(Path.GetFullPath(Path.GetDirectoryName(documentFile)), path));

        private static readonly System.Text.RegularExpressions.Regex SubmachinePath =
            new System.Text.RegularExpressions.Regex(@"(""submachine""\s*:\s*)(""(?:[^""\\]|\\.)*"")");

        /// <summary>
        /// The text of the model file <paramref name="documentFile"/> with its submachine paths that lead to
        /// <paramref name="from"/> leading to <paramref name="to"/> instead (full paths), the rest of the text unchanged;
        /// <paramref name="text"/> itself when none leads there.
        /// </summary>
        public static string Retarget(string text, string documentFile, string from, string to) =>
            SubmachinePath.Replace(text, m =>
            {
                string path;
                try
                {
                    path = ClipboardJson.ParseJson(m.Groups[2].Value) as string;
                }
                catch (FormatException)
                {
                    return m.Value;
                }
                return string.IsNullOrEmpty(path) || !SamePath(ResolvePath(documentFile, path), from) ? m.Value : m.Groups[1].Value + ClipboardJson.Quote(For(documentFile, to));
            });

        /// <summary>Whether two full paths name the same file (without case on Windows).</summary>
        public static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        /// <summary>The file and element id an old file's href points to, relative to <paramref name="documentFile"/>.</summary>
        public static (string File, string Id) Resolve(string documentFile, string href)
        {
            var hash = href.IndexOf('#');
            var file = hash >= 0 ? href.Substring(0, hash) : href;
            // As href.split('#') in the other editions: the id ends at a second #.
            var id = hash >= 0 ? href.Substring(hash + 1).Split('#')[0] : "";
            var path = Path.GetFullPath(JoinFull(Path.GetFullPath(Path.GetDirectoryName(documentFile)), DecodeUri(file)));
            return (path, id);
        }
    }

    /// <summary>Works out which machines a document can use as submachines, and what its submachine states refer to.</summary>
    public static class SubmachineResolver
    {
        /// <param name="documentFile">The document being edited.</param>
        /// <param name="candidates">Other *.fsm files of the workspace.</param>
        /// <param name="summaryOf">Reads a file's summary (null when missing or unreadable).</param>
        /// <param name="display">Path shown to the user.</param>
        public static List<MachineInfo> ListMachines(string documentFile, IEnumerable<string> candidates, Func<string, MachineSummary> summaryOf, Func<string, string> display)
        {
            var output = new List<MachineInfo>();
            foreach (var file in candidates)
            {
                if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(documentFile), StringComparison.OrdinalIgnoreCase)) continue;
                var s = summaryOf(file);
                if (s == null) continue;
                output.Add(new MachineInfo { Href = Hrefs.For(documentFile, file), Name = s.Name, File = display(file), Points = s.Points, DefaultEntry = s.DefaultEntry, Path = file });
            }
            return output.OrderBy(m => m.Name, StringComparer.CurrentCulture).ToList();
        }

        /// <summary>
        /// Reads the machines referenced by submachine states (by path), to learn their names and connection points, and
        /// what entering them leads to at once (seeing into their own submachines).
        /// </summary>
        public static Dictionary<string, SubmachineInfo> Resolve(string documentFile, FsmModel model, IReadOnlyList<MachineInfo> machines, Func<string, MachineSummary> summaryOf, Func<string, string> display) =>
            Summaries(Path.GetFullPath(documentFile), model, (from, href) =>
            {
                // A machine of the workspace: read where the workspace listed it.
                var known = string.Equals(from, Path.GetFullPath(documentFile), StringComparison.OrdinalIgnoreCase) ? machines.FirstOrDefault(m => m.Href == href) : null;
                var file = known != null && known.Path.Length > 0 ? known.Path : null;
                if (file == null)
                {
                    // Outside the workspace, or written with a different relative path.
                    try
                    {
                        file = Path.GetFullPath(Hrefs.ResolvePath(from, href));
                    }
                    catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
                    {
                        // Not a file path (characters a path can't hold): a machine that can't be found.
                        return null;
                    }
                }
                var s = summaryOf(file);
                return s == null ? null : new FoundMachine(file, known?.File ?? display(file), s);
            });

        /// <summary>A machine found at a submachine state's path; <see cref="Key"/> names its file.</summary>
        public sealed class FoundMachine
        {
            public FoundMachine(string key, string file, MachineSummary summary)
            {
                Key = key;
                File = file;
                Summary = summary;
            }

            public string Key { get; }
            public string File { get; }
            public MachineSummary Summary { get; }
        }

        /// <summary>
        /// The summaries of the machines <paramref name="model"/>'s submachine states reference, for
        /// <see cref="Validation.Validate"/>: <paramref name="find"/> gives the machine at a path from the file
        /// <paramref name="key"/> (null: none). Each one's <see cref="SubmachineInfo.AtOnce"/> sees into its own
        /// submachines, and theirs, down to a machine already on the way; one that leads back to a machine on the way is
        /// <see cref="SubmachineInfo.Recursive"/> (it would contain itself, which validation reports).
        /// </summary>
        public static Dictionary<string, SubmachineInfo> Summaries(string key, FsmModel model, Func<string, string, FoundMachine> find) =>
            Summarize(key, model, find, new[] { key }).Info;

        /// <summary><see cref="Summaries"/>, and the machines of <paramref name="visiting"/> (from the first one down to <paramref name="key"/>) reached again.</summary>
        private static (Dictionary<string, SubmachineInfo> Info, HashSet<string> Reached) Summarize(string key, FsmModel model, Func<string, string, FoundMachine> find, IReadOnlyList<string> visiting)
        {
            var info = new Dictionary<string, SubmachineInfo>();
            var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool OnTheWay(string k) => visiting.Contains(k, StringComparer.OrdinalIgnoreCase);
            foreach (var href in model.Vertices.Where(v => v.Type == VertexType.State && v.Submachine.Length > 0).Select(v => v.Submachine).Distinct())
            {
                var m = find(key, href);
                if (m == null)
                {
                    info[href] = new SubmachineInfo { Found = false };
                    continue;
                }
                var seen = new MachineAtOnce();
                bool recursive;
                if (OnTheWay(m.Key))
                {
                    reached.Add(m.Key);
                    recursive = true;
                }
                else
                {
                    var inner = Summarize(m.Key, m.Summary.Model, find, visiting.Concat(new[] { m.Key }).ToList());
                    seen = Validation.AtOnceOf(m.Summary.Model, inner.Info);
                    var back = inner.Reached.Where(OnTheWay).ToList();
                    reached.UnionWith(back);
                    recursive = back.Count > 0;
                }
                info[href] = new SubmachineInfo { Found = true, Name = m.Summary.Name, File = m.File, Points = m.Summary.Points, DefaultEntry = m.Summary.DefaultEntry, AtOnce = seen, Recursive = recursive };
            }
            return (info, reached);
        }
    }
}
