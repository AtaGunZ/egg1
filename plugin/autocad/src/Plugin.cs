using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Exception = System.Exception;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(BimCheck.AutoCad.Plugin))]

namespace BimCheck.AutoCad
{
    /// <summary>Loaded automatically by AutoCAD (autoloader bundle); nothing to NETLOAD.</summary>
    public class Plugin : IExtensionApplication
    {
        public void Initialize()
        {
            var dm = AcApp.DocumentManager;
            foreach (Document d in dm) Hook(d);
            dm.DocumentCreated += (_, e) => Hook(e.Document);
            dm.DocumentBecameCurrent += (_, e) => { if (e.Document != null && ReviewPalette.IsOpen) ShowBoundProject(e.Document); };
            dm.MdiActiveDocument?.Editor.WriteMessage("\nBIMCheck loaded. Type BIMCHECK to check this drawing.\n");
        }

        public void Terminate() => EngineHost.Shutdown();

        private static void Hook(Document doc) => doc.Database.SaveComplete += OnSaved;

        private static void OnSaved(object sender, DatabaseIOEventArgs e)
        {
            if (!Settings.Current.AutoCheckOnSave || !ReviewPalette.IsOpen) return;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !ReferenceEquals(doc.Database, sender)) return;
            try { if (ProjectBinding.Read(doc.Database) == null) return; } catch (Exception) { return; }   // only drawings already checked once
            CheckService.Run(doc, quiet: true);
        }

        /// <summary>Show the panel's findings for this drawing if it was checked before and the engine is running.</summary>
        internal static void ShowBoundProject(Document doc)
        {
            try
            {
                var url = EngineHost.CurrentUrl;
                var id = ProjectBinding.Read(doc.Database);
                if (url != null && id != null) ReviewPalette.Control?.Navigate(new ApiClient(url).ProjectUrl(id));
                else if (ReviewPalette.Control?.CurrentUrl == null) ReviewPalette.Control?.ShowStatus("BIMCheck", "Run BIMCHECK to check this drawing.");
            }
            catch (Exception) { /* switching drawings must never fail loudly */ }
        }
    }
}
