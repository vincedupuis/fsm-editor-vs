using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using EnvDTE;
using EnvDTE80;
using FsmEditor.Core;
using FsmEditor.Editor;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace FsmEditor.Services
{
    /// <summary>
    /// After a save: a machine whose name isn't its files' renames them (<c>&lt;name&gt;.fsm</c> and, through
    /// <see cref="LayoutRenames"/>, <c>&lt;name&gt;.fsm.layout</c>), and the machines of its solution's folder (or its own folder) that use it as a
    /// submachine follow, except those with unsaved changes (named in a warning). Not when a file already has the new
    /// name.
    /// </summary>
    internal static class NameRenames
    {
        private static readonly Regex ValidName = new Regex("^[A-Za-z_][A-Za-z0-9_]*$");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static void FollowName(FsmDocument doc)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var name = doc.State.Model?.Name;
            if (doc.ReadOnly || doc.Dirty || doc.Merge != null || name == null || !ValidName.IsMatch(name)) return;
            var from = doc.Path;
            var current = Path.GetFileNameWithoutExtension(from);
            if (name == current) return;
            var to = Path.Combine(Path.GetDirectoryName(from), name + ".fsm");
            // A change of case only is the same file on Windows.
            if (!string.Equals(name, current, StringComparison.OrdinalIgnoreCase))
            {
                var taken = File.Exists(to) ? to : File.Exists(MachineFiles.LayoutPathOf(to)) ? MachineFiles.LayoutPathOf(to) : null;
                if (taken != null)
                {
                    Show($"{Path.GetFileName(from)} keeps its name: {Path.GetFileName(taken)} already exists.", OLEMSGICON.OLEMSGICON_WARNING);
                    return;
                }
            }
            if (!Rename(from, to))
            {
                Show($"{Path.GetFileName(from)} could not be renamed {Path.GetFileName(to)}.", OLEMSGICON.OLEMSGICON_CRITICAL);
                return;
            }
            var skipped = new List<string>();
            foreach (var file in FsmWorkspace.Instance.FindMachineFiles(FsmWorkspace.Instance.RootFor(to)))
            {
                if (Hrefs.SamePath(file, to)) continue;
                try
                {
                    var text = File.ReadAllText(file);
                    var retargeted = Hrefs.Retarget(text, file, from, to);
                    if (retargeted == text) continue;
                    if (IsDirty(file))
                    {
                        skipped.Add(Path.GetFileName(file));
                        continue;
                    }
                    File.WriteAllText(file, retargeted, Utf8);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    skipped.Add(Path.GetFileName(file));
                }
            }
            if (skipped.Count > 0) Show($"Still using {Path.GetFileName(from)} as a submachine, as they have unsaved changes or can't be written: {string.Join(", ", skipped)}.", OLEMSGICON.OLEMSGICON_WARNING);
            FsmWorkspace.Instance.ResyncAll();
        }

        /// <summary>
        /// Renames the model file: its project item when a project lists it (the project reports the rename, and the
        /// layout file follows), else the file, with its open document (the folder's watcher moves the layout file).
        /// </summary>
        private static bool Rename(string from, string to)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var item = (Package.GetGlobalService(typeof(DTE)) as DTE2)?.Solution?.FindProjectItem(from);
                if (item != null && string.Equals(item.FileNames[1], from, StringComparison.OrdinalIgnoreCase))
                {
                    item.Name = Path.GetFileName(to);
                    return true;
                }
            }
            catch (Exception e) when (e is COMException || e is ArgumentException || e is InvalidOperationException || e is NotImplementedException)
            {
                // renamed as a file below (Miscellaneous Files' items, an open folder's, can't be renamed: NotImplementedException)
            }
            try
            {
                File.Move(from, to);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
            if (Package.GetGlobalService(typeof(SVsRunningDocumentTable)) is IVsRunningDocumentTable rdt)
            {
                rdt.RenameDocument(from, to, VSConstants.HIERARCHY_DONTCHANGE, VSConstants.VSITEMID_NIL);
            }
            return true;
        }

        /// <summary>The file is open with unsaved changes (in a diagram or a text editor).</summary>
        private static bool IsDirty(string file)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (var info in new RunningDocumentTable(ServiceProvider.GlobalProvider))
            {
                if (info.Moniker == null || !Hrefs.SamePath(FsmDocuments.SafeFullPath(info.Moniker), file)) continue;
                if (info.DocData is IVsPersistDocData data && ErrorHandler.Succeeded(data.IsDocDataDirty(out var dirty)) && dirty != 0) return true;
            }
            return false;
        }

        private static void Show(string message, OLEMSGICON icon)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.ShowMessageBox(ServiceProvider.GlobalProvider, message, "FSM Editor", icon, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }
    }
}
