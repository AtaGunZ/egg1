using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace BimCheck.AutoCad
{
    /// <summary>Takes the architect to the offending objects: zooms the view to them and selects them.</summary>
    internal static class Zoomer
    {
        /// <summary>Returns how many of the handles still exist in the drawing.</summary>
        public static int ZoomTo(Document? doc, IReadOnlyCollection<string> handles)
        {
            if (doc == null || handles.Count == 0) return 0;
            var ed = doc.Editor;
            // The call comes from the panel, outside an AutoCAD command: the document must be locked.
            using (doc.LockDocument())
            {
                var db = doc.Database;
                var ids = new List<ObjectId>();
                Extents3d? ext = null;
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    foreach (var h in handles)
                    {
                        if (!long.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) continue;
                        if (!db.TryGetObjectId(new Handle(v), out var id) || id.IsNull || id.IsErased) continue;
                        if (!(tr.GetObject(id, OpenMode.ForRead) is Entity ent)) continue;
                        try
                        {
                            var b = ent.GeometricExtents;
                            if (ext == null) ext = b; else { var e0 = ext.Value; e0.AddExtents(b); ext = e0; }
                            ids.Add(id);
                        }
                        catch { /* objects without extents cannot be zoomed to */ }
                    }
                    tr.Commit();
                }

                if (ext == null)
                {
                    ed.WriteMessage("\nBIMCheck: those objects are no longer in the drawing. Run BIMCHECK again to refresh the findings.\n");
                    return 0;
                }

                // Zooming to model-space objects only makes sense from the Model tab.
                if (!db.TileMode) Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("TILEMODE", 1);

                ZoomExtents(ed, db, ext.Value);
                try { ed.SetImpliedSelection(ids.ToArray()); } catch { /* selection is a nicety */ }
                ed.UpdateScreen();
                return ids.Count;
            }
        }

        private static void ZoomExtents(Editor ed, Database db, Extents3d ext)
        {
            using var view = ed.GetCurrentView();

            // world -> view (DCS) transform of the current view
            var dcs = Matrix3d.PlaneToWorld(view.ViewDirection);
            dcs = Matrix3d.Displacement(view.Target - Point3d.Origin) * Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) * dcs;
            dcs = dcs.Inverse();
            ext.TransformBy(dcs);

            // never zoom in closer than ~3% of the drawing (a lone text label would otherwise fill the screen)
            double drawingSpan = db.Extmax.DistanceTo(db.Extmin);
            double minSpan = double.IsNaN(drawingSpan) || drawingSpan > 1e12 ? 1.0 : Math.Max(drawingSpan * 0.03, 1e-3);

            double w = Math.Max(ext.MaxPoint.X - ext.MinPoint.X, minSpan);
            double h = Math.Max(ext.MaxPoint.Y - ext.MinPoint.Y, minSpan);
            double cx = (ext.MaxPoint.X + ext.MinPoint.X) / 2.0, cy = (ext.MaxPoint.Y + ext.MinPoint.Y) / 2.0;

            double ratio = view.Height > 0 ? view.Width / view.Height : 1.0;
            const double pad = 1.35;
            double vw = w * pad, vh = h * pad;
            if (vw / vh > ratio) vh = vw / ratio; else vw = vh * ratio;

            view.CenterPoint = new Point2d(cx, cy);
            view.Width = vw;
            view.Height = vh;
            ed.SetCurrentView(view);
        }
    }
}
