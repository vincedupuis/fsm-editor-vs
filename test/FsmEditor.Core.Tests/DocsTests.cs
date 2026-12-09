using System;
using System.IO;
using System.Linq;
using Xunit;

namespace FsmEditor.Core.Tests
{
    /// <summary>
    /// docs/UML-CONFORMANCE.md and docs/conformance/ are a copy of fsm-cli's, of the version fsm-editor-common pins
    /// (src/FsmEditor.Vsix/cli/docs, which scripts/fetch-common.sh copies): compared byte for byte.
    /// <c>FSM_UPDATE_DOCS=1 dotnet test</c> rewrites the copy.
    /// </summary>
    public class DocsTests
    {
        /// <summary>The repo's root: the folder of FsmEditor.sln, above the test's output folder.</summary>
        private static string Root()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FsmEditor.sln"))) return dir.FullName;
            }
            throw new InvalidOperationException("FsmEditor.sln not found above " + AppContext.BaseDirectory);
        }

        /// <summary>UML-CONFORMANCE.md and the files of conformance/ under <paramref name="dir"/>, relative to it.</summary>
        private static string[] Files(string dir)
        {
            var conformance = Path.Combine(dir, "conformance");
            var files = Directory.Exists(conformance)
                ? Directory.GetFiles(conformance, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
                : Enumerable.Empty<string>();
            var doc = File.Exists(Path.Combine(dir, "UML-CONFORMANCE.md")) ? new[] { "UML-CONFORMANCE.md" } : Array.Empty<string>();
            return doc.Concat(files.OrderBy(f => f, StringComparer.Ordinal)).ToArray();
        }

        [Fact]
        public void UmlConformanceIsFsmClis()
        {
            var root = Root();
            var source = Path.Combine(root, "src", "FsmEditor.Vsix", "cli", "docs");
            var copy = Path.Combine(root, "docs");
            Assert.True(File.Exists(Path.Combine(source, "UML-CONFORMANCE.md")), "cli/docs: run scripts/fetch-common.sh");
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FSM_UPDATE_DOCS")))
            {
                var old = Path.Combine(copy, "conformance");
                if (Directory.Exists(old)) Directory.Delete(old, true);
                foreach (var f in Files(source))
                {
                    var target = Path.Combine(copy, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine(source, f), target, true);
                }
            }
            var expected = Files(source);
            Assert.Equal(expected, Files(copy));
            var differ = expected.Where(f => !File.ReadAllBytes(Path.Combine(source, f)).SequenceEqual(File.ReadAllBytes(Path.Combine(copy, f))));
            Assert.Empty(differ);
        }
    }
}
