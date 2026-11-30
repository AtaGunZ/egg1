using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace BimCheck.AutoCad
{
    /// <summary>Remembers which engine project belongs to a drawing, inside the DWG itself (named objects dictionary).</summary>
    internal static class ProjectBinding
    {
        private const string Key = "BIMCHECK_PROJECT";

        public static string? Read(Database db)
        {
            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!nod.Contains(Key)) return null;
            var xr = (Xrecord)tr.GetObject(nod.GetAt(Key), OpenMode.ForRead);
            using var data = xr.Data;
            if (data == null) return null;
            foreach (var tv in data)
                if (tv.TypeCode == (int)DxfCode.Text) return tv.Value as string;
            return null;
        }

        public static void Write(Document doc, string projectId)
        {
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(doc.Database.NamedObjectsDictionaryId, OpenMode.ForWrite);
                var xr = new Xrecord { Data = new ResultBuffer(new TypedValue((int)DxfCode.Text, projectId)) };
                nod.SetAt(Key, xr);
                tr.AddNewlyCreatedDBObject(xr, true);
                tr.Commit();
            }
        }
    }
}
