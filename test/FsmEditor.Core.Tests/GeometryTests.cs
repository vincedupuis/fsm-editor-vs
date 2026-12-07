using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace FsmEditor.Core.Tests
{
    /// <summary>
    /// Geometry parity with fsm-cli, the reference: <c>geometry/</c> is a copy of its <c>tests/drawings</c>
    /// (machines and the SVG <c>fsm export</c> draws for them, text measured with
    /// <see cref="Geometry.EstimateLabelWidth"/>). After a geometry change there, copy the folder here and port the
    /// change until this passes.
    /// </summary>
    public class GeometryTests
    {
        private static string Dir => Path.Combine(AppContext.BaseDirectory, "geometry");

        [Fact]
        public void DrawsTheGeometryFixturesAsTheReferenceSvgs()
        {
            var names = Directory.GetFiles(Dir, "*.fsm").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Assert.True(names.Count >= 20, $"{names.Count} fixtures in {Dir}");
            var failed = new List<string>();
            foreach (var name in names)
            {
                var file = Path.Combine(Dir, name);
                var session = new DiagramSession(Load.LoadModel(File.ReadAllText(file + ".fsm"), File.ReadAllText(file + ".fsm.layout")));
                var svg = SvgExport.Export(session);
                var reference = File.ReadAllText(file + ".svg").Replace("\r\n", "\n");
                if (svg != reference) failed.Add(name);
            }
            Assert.True(failed.Count == 0, "drawn differently from fsm-cli's SVG: " + string.Join(", ", failed));
        }

        /// <summary>The SVG and PNG exports: fsm-cli's drawing of the model, through the sidecar.</summary>
        [Fact]
        public void ExportsDrawWhatFsmCliDraws()
        {
            foreach (var name in new[] { "MediaPlayer", "Order" })
            {
                var file = Path.Combine(Dir, name);
                var model = Load.LoadModel(File.ReadAllText(file + ".fsm"), File.ReadAllText(file + ".fsm.layout"));
                Assert.Equal(File.ReadAllText(file + ".svg").Replace("\r\n", "\n"), Images.Svg(model));
                var png = Images.Png(model);
                Assert.Equal("PNG", System.Text.Encoding.ASCII.GetString(png, 1, 3));
            }
            Assert.Throws<CommonException>(() => Images.Svg(new FsmModel { Transitions = { new Transition { Id = "t", Source = "nowhere", Target = "x" } } }));
        }
    }
}
