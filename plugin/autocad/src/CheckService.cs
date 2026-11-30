using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;

namespace BimCheck.AutoCad
{
    /// <summary>
    /// "Check this drawing": read it from AutoCAD (main thread, a second or two), then hand it to the engine in the background
    /// so AutoCAD stays responsive. Results come back into the panel and onto the command line.
    /// </summary>
    internal static class CheckService
    {
        private static int _running;

        /// <param name="quiet">Automatic run after a save: do not open or steal the panel, only refresh it.</param>
        public static void Run(Document doc, bool quiet)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                if (!quiet) doc.Editor.WriteMessage("\nBIMCheck: a check is already running.\n");
                return;
            }

            var ed = doc.Editor;
            var ctx = SynchronizationContext.Current;
            ReviewControl panel = quiet && ReviewPalette.Control != null ? ReviewPalette.Control : ReviewPalette.Show();
            try
            {
                if (!quiet) panel.ShowStatus("BIMCheck", "Reading the drawing...");
                var export = DrawingExporter.Export(doc.Database);
                var name = DrawingExporter.DisplayName(doc.Database);
                string? projectId = ProjectBinding.Read(doc.Database);
                if (!quiet || panel.CurrentUrl == null)
                    panel.ShowStatus("BIMCheck", $"Checking {export.Entities:N0} objects...\r\n\r\nThe first check in a session also starts the engine; that can take a few seconds.");
                ed.WriteMessage($"\nBIMCheck: checking {export.Entities:N0} objects{(export.Skipped > 0 ? $" ({export.Skipped} unreadable skipped)" : "")}...\n");

                _ = Task.Run(async () =>
                {
                    try
                    {
                        var url = await EngineHost.EnsureStartedAsync().ConfigureAwait(false);
                        var api = new ApiClient(url);
                        bool created = false;
                        if (projectId == null || !await api.ProjectExistsAsync(projectId).ConfigureAwait(false))
                        {
                            projectId = await api.CreateProjectAsync(Path.GetFileNameWithoutExtension(name)).ConfigureAwait(false);
                            created = true;
                        }
                        var s = await api.UploadDrawingAsync(projectId, name, export.Json).ConfigureAwait(false);
                        var pid = projectId;
                        Post(ctx, () =>
                        {
                            if (created) { try { ProjectBinding.Write(doc, pid); } catch (Exception) { /* binding is a convenience */ } }
                            panel.Navigate(api.ProjectUrl(pid));
                            ed.WriteMessage($"\nBIMCheck: {s.Violations} violation(s), {s.Reviews} to review, {s.Passes} passed.\n");
                        });
                    }
                    catch (Exception ex)
                    {
                        Post(ctx, () =>
                        {
                            panel.ShowStatus("BIMCheck could not check this drawing", ex.Message, true);
                            ed.WriteMessage("\nBIMCheck: " + FirstLine(ex.Message) + "\n");
                        });
                    }
                    finally { Interlocked.Exchange(ref _running, 0); }
                });
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _running, 0);
                panel.ShowStatus("BIMCheck could not read this drawing", ex.Message, true);
                ed.WriteMessage("\nBIMCheck: " + FirstLine(ex.Message) + "\n");
            }
        }

        private static string FirstLine(string s) { var i = s.IndexOf('\n'); return i < 0 ? s : s.Substring(0, i).TrimEnd('\r'); }

        private static void Post(SynchronizationContext? ctx, Action a)
        {
            if (ctx != null) ctx.Post(_ => a(), null); else a();
        }
    }
}
