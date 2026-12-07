using System;
using System.Collections.Generic;

namespace FsmEditor.Core
{
    /// <summary>
    /// The SVG and PNG exports: a model drawn as fsm-cli's <c>fsm export</c> draws its two files once written, by
    /// fsm-editor-common (<see cref="Common"/>). The canvas draws the same with <see cref="Geometry"/>, its port.
    /// </summary>
    public static class Images
    {
        /// <summary>A standalone SVG document, cropped to the diagram's content, in a light theme.</summary>
        public static string Svg(FsmModel model) => Render(model, "svg");

        /// <summary>A PNG image at twice the SVG's size (less when a side would exceed 16384 pixels), with the system's fonts.</summary>
        public static byte[] Png(FsmModel model) => Convert.FromBase64String(Render(model, "png"));

        private static string Render(FsmModel model, string format) =>
            ModelJson.Str(Common.Call("render", Common.Args(("model", ModelJson.Write(model)), ("format", Common.Str(format)))) as Dictionary<string, object>, format);
    }
}
