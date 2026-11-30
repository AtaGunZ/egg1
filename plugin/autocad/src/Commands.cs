using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Exception = System.Exception;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(BimCheck.AutoCad.Commands))]

namespace BimCheck.AutoCad
{
    public class Commands
    {
        /// <summary>Check the open drawing against the regulation and show the findings in the panel.</summary>
        [CommandMethod("BIMCHECK", CommandFlags.Session)]
        public void Check()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc != null) CheckService.Run(doc, quiet: false);
        }

        /// <summary>Open (or close) the panel without re-checking.</summary>
        [CommandMethod("BIMCHECKPANEL", CommandFlags.Session)]
        public void Panel()
        {
            ReviewPalette.Show();
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc != null && ReviewPalette.Control?.CurrentUrl == null) Plugin.ShowBoundProject(doc);
        }

        /// <summary>Turn the automatic re-check on every save on or off.</summary>
        [CommandMethod("BIMCHECKAUTO", CommandFlags.Session)]
        public void Auto()
        {
            var s = Settings.Current;
            s.AutoCheckOnSave = !s.AutoCheckOnSave;
            s.Save();
            AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage($"\nBIMCheck: automatic check on save is {(s.AutoCheckOnSave ? "ON" : "OFF")}.\n");
        }

        /// <summary>Write what the engine would receive to a file next to the drawing (for support and for collecting test drawings).</summary>
        [CommandMethod("BIMCHECKEXPORT", CommandFlags.Session)]
        public void Export()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var ed = doc.Editor;
            try
            {
                var res = DrawingExporter.Export(doc.Database);
                var dir = string.IsNullOrEmpty(doc.Database.Filename) ? Path.GetTempPath() : Path.GetDirectoryName(doc.Database.Filename)!;
                var path = Path.Combine(dir, Path.GetFileNameWithoutExtension(res.FileName) + ".bimcheck.json");
                File.WriteAllBytes(path, res.Json);
                ed.WriteMessage($"\nBIMCheck: wrote {res.Entities:N0} objects to {path}\n");
            }
            catch (Exception ex) { ed.WriteMessage("\nBIMCheck: export failed: " + ex.Message + "\n"); }
        }
    }
}
