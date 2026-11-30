using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace BimCheck.AutoCad
{
    /// <summary>
    /// Reads the OPEN drawing straight from AutoCAD and writes the "CAD export" JSON the BIMCheck engine understands
    /// (docs/CONTRACT_CHANGES.md): the same shape the engine's DWG bridge produces, plus the entity <c>handle</c>, so every
    /// finding can point back at real objects. Units are the drawing's own; the engine detects and converts them.
    /// </summary>
    internal static class DrawingExporter
    {
        public sealed class Result
        {
            public byte[] Json = Array.Empty<byte>();
            public string FileName = "drawing.dwg";
            public int Entities;
            public int Skipped;
        }

        public static Result Export(Database db)
        {
            var res = new Result { FileName = DisplayName(db) };
            using var ms = new MemoryStream(1 << 20);
            using var buf = new MemoryStream(4096);
            using var scratch = new Utf8JsonWriter(buf);   // one entity at a time, so a failing object can be dropped cleanly
            using (var w = new Utf8JsonWriter(ms))
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                w.WriteStartObject();
                w.WriteNumber("bridge_version", 1);
                w.WriteString("producer", "autocad-plugin");
                w.WriteString("drawing_name", res.FileName);
                w.WriteString("dwg_version", db.LastSavedAsVersion.ToString());
                WriteHeader(w, db);
                WriteLayers(w, db, tr);

                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var model = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                var usedBlocks = new Dictionary<ObjectId, string>();   // block definitions referenced (directly or nested)
                var queue = new Queue<ObjectId>();

                w.WriteStartArray("modelspace");
                foreach (ObjectId id in model)
                {
                    if (id.IsErased) continue;
                    var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    if (Emit(w, scratch, buf, tr, ent)) res.Entities++; else res.Skipped++;
                    if (ent is BlockReference br && !usedBlocks.ContainsKey(br.BlockTableRecord))
                    {
                        usedBlocks[br.BlockTableRecord] = "";
                        queue.Enqueue(br.BlockTableRecord);
                    }
                }
                w.WriteEndArray();

                // block definitions, including blocks nested in blocks
                w.WriteStartObject("blocks");
                while (queue.Count > 0)
                {
                    var btrId = queue.Dequeue();
                    var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                    if (btr.IsLayout) continue;
                    w.WriteStartObject(btr.Name);
                    w.WritePropertyName("base");
                    WritePoint(w, btr.Origin);
                    w.WriteStartArray("entities");
                    foreach (ObjectId id in btr)
                    {
                        if (id.IsErased) continue;
                        var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (ent == null) continue;
                        if (Emit(w, scratch, buf, tr, ent)) res.Entities++; else res.Skipped++;
                        if (ent is BlockReference nested && !usedBlocks.ContainsKey(nested.BlockTableRecord))
                        {
                            usedBlocks[nested.BlockTableRecord] = "";
                            queue.Enqueue(nested.BlockTableRecord);
                        }
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndObject();

                w.WriteEndObject();
                tr.Commit();
            }
            res.Json = ms.ToArray();
            return res;
        }

        public static string DisplayName(Database db)
        {
            var f = db.Filename;
            return string.IsNullOrEmpty(f) ? "Drawing1.dwg" : Path.GetFileName(f);
        }

        // ------------------------------------------------------------------------------------------------ header / layers
        private static void WriteHeader(Utf8JsonWriter w, Database db)
        {
            w.WriteStartObject("header");
            w.WriteNumber("INSUNITS", (int)db.Insunits);   // UnitsValue uses the same codes as $INSUNITS
            w.WriteNumber("MEASUREMENT", (int)db.Measurement);
            w.WriteNumber("LUNITS", db.Lunits);
            w.WriteNumber("DIMSCALE", db.Dimscale);
            w.WriteNumber("DIMLFAC", db.Dimlfac);
            w.WritePropertyName("EXTMIN"); WritePoint(w, db.Extmin);
            w.WritePropertyName("EXTMAX"); WritePoint(w, db.Extmax);
            w.WriteEndObject();
        }

        private static void WriteLayers(Utf8JsonWriter w, Database db, Transaction tr)
        {
            w.WriteStartArray("layers");
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in lt)
            {
                var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                w.WriteStartObject();
                w.WriteString("name", l.Name);
                w.WriteNumber("color", l.Color.ColorIndex);
                w.WriteBoolean("frozen", l.IsFrozen);
                w.WriteBoolean("off", l.IsOff);
                w.WriteBoolean("locked", l.IsLocked);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        // ------------------------------------------------------------------------------------------------ entities
        private static void Begin(Utf8JsonWriter w, string type, Entity e)
        {
            w.WriteStartObject();
            w.WriteString("type", type);
            w.WriteString("layer", e.Layer);
            w.WriteString("handle", e.Handle.ToString());
        }

        /// <summary>Serialises one entity into the scratch buffer and, only if that succeeded, appends it to the output.</summary>
        private static bool Emit(Utf8JsonWriter output, Utf8JsonWriter scratch, MemoryStream buf, Transaction tr, Entity e)
        {
            buf.SetLength(0);
            scratch.Reset(buf);
            if (!WriteEntity(scratch, tr, e)) return false;
            scratch.Flush();
            output.WriteRawValue(new ReadOnlySpan<byte>(buf.GetBuffer(), 0, (int)buf.Length), skipInputValidation: true);
            return true;
        }

        /// <summary>Writes one entity in the engine's vocabulary. Returns false when the entity kind carries nothing usable or cannot be read.</summary>
        private static bool WriteEntity(Utf8JsonWriter w, Transaction tr, Entity e)
        {
            try
            {
                switch (e)
                {
                    case Line l:
                        Begin(w, "LINE", e);
                        w.WritePropertyName("startPoint"); WritePoint(w, l.StartPoint);
                        w.WritePropertyName("endPoint"); WritePoint(w, l.EndPoint);
                        break;

                    case Autodesk.AutoCAD.DatabaseServices.Polyline pl:
                        Begin(w, "LWPOLYLINE", e);
                        w.WriteNumber("flag", pl.Closed ? 512 : 0);
                        w.WriteNumber("constantWidth", pl.ConstantWidth);
                        w.WriteStartArray("vertices");
                        for (int i = 0; i < pl.NumberOfVertices; i++)
                        {
                            var p = pl.GetPoint2dAt(i);
                            WriteVertex(w, p.X, p.Y, pl.GetBulgeAt(i));
                        }
                        w.WriteEndArray();
                        break;

                    case Polyline2d p2:
                        Begin(w, "POLYLINE", e);
                        w.WriteNumber("flag", p2.Closed ? 1 : 0);
                        w.WriteStartArray("vertices");
                        foreach (ObjectId vid in p2)
                        {
                            var v = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead);
                            WriteVertex(w, v.Position.X, v.Position.Y, v.Bulge);
                        }
                        w.WriteEndArray();
                        break;

                    case Polyline3d p3:
                        Begin(w, "POLYLINE", e);
                        w.WriteNumber("flag", p3.Closed ? 1 : 0);
                        w.WriteStartArray("vertices");
                        foreach (ObjectId vid in p3)
                        {
                            var v = (PolylineVertex3d)tr.GetObject(vid, OpenMode.ForRead);
                            WriteVertex(w, v.Position.X, v.Position.Y, 0);
                        }
                        w.WriteEndArray();
                        break;

                    case Circle c:
                        Begin(w, "CIRCLE", e);
                        w.WritePropertyName("center"); WritePoint(w, c.Center);
                        w.WriteNumber("radius", R(c.Radius));
                        break;

                    case Arc a:
                        Begin(w, "ARC", e);
                        w.WritePropertyName("center"); WritePoint(w, a.Center);
                        w.WriteNumber("radius", R(a.Radius));
                        w.WriteNumber("startAngle", R(a.StartAngle));
                        w.WriteNumber("endAngle", R(a.EndAngle));
                        break;

                    case Ellipse el:
                        Begin(w, "ELLIPSE", e);
                        w.WritePropertyName("center"); WritePoint(w, el.Center);
                        w.WritePropertyName("majorAxisEndPoint"); WritePoint(w, new Point3d(el.MajorAxis.X, el.MajorAxis.Y, el.MajorAxis.Z));
                        w.WriteNumber("axisRatio", R(el.RadiusRatio));
                        w.WriteNumber("startAngle", R(el.StartAngle));
                        w.WriteNumber("endAngle", R(el.EndAngle));
                        break;

                    case AttributeDefinition:
                        return false;   // attribute definitions inside block definitions are templates, not content

                    case DBText t:
                        Begin(w, "TEXT", e);
                        w.WriteString("text", t.TextString);
                        w.WritePropertyName("startPoint"); WritePoint(w, t.Position);
                        w.WriteNumber("textHeight", R(t.Height));
                        w.WriteNumber("rotation", R(t.Rotation));
                        break;

                    case MText m:
                        Begin(w, "MTEXT", e);
                        w.WriteString("text", m.Contents);
                        w.WritePropertyName("insertionPoint"); WritePoint(w, m.Location);
                        w.WriteNumber("textHeight", R(m.TextHeight));
                        w.WriteNumber("rotation", R(m.Rotation));
                        break;

                    case Hatch h:
                        Begin(w, "HATCH", e);
                        w.WriteBoolean("solidFill", string.Equals(h.PatternName, "SOLID", StringComparison.OrdinalIgnoreCase));
                        w.WriteString("patternName", h.PatternName);
                        WriteHatchPaths(w, h);
                        break;

                    case BlockReference br:
                        Begin(w, "INSERT", e);
                        w.WriteString("name", BlockName(tr, br));
                        w.WritePropertyName("insertionPoint"); WritePoint(w, br.Position);
                        w.WriteNumber("xScale", R(br.ScaleFactors.X));
                        w.WriteNumber("yScale", R(br.ScaleFactors.Y));
                        w.WriteNumber("zScale", R(br.ScaleFactors.Z));
                        w.WriteNumber("rotation", R(br.Rotation));
                        if (br is MInsertBlock mi)
                        {
                            w.WriteNumber("columnCount", mi.Columns);
                            w.WriteNumber("rowCount", mi.Rows);
                            w.WriteNumber("columnSpacing", R(mi.ColumnSpacing));
                            w.WriteNumber("rowSpacing", R(mi.RowSpacing));
                        }
                        w.WriteStartArray("attribs");
                        foreach (ObjectId aid in br.AttributeCollection)
                        {
                            var ar = (AttributeReference)tr.GetObject(aid, OpenMode.ForRead);
                            w.WriteStartObject();
                            w.WriteString("type", "ATTRIB");
                            w.WriteString("layer", ar.Layer);
                            w.WriteString("tag", ar.Tag);
                            w.WriteStartObject("text");
                            w.WriteString("text", ar.TextString);
                            w.WritePropertyName("startPoint"); WritePoint(w, ar.Position);
                            w.WriteNumber("textHeight", R(ar.Height));
                            w.WriteNumber("rotation", R(ar.Rotation));
                            w.WriteEndObject();
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                        break;

                    case AlignedDimension ad:
                        Begin(w, "DIMENSION", e);
                        WriteDimension(w, ad.DimensionText, ad.Measurement, 1, ad.XLine1Point, ad.XLine2Point, ad.DimLinePoint, ad.TextPosition, 0);
                        break;

                    case RotatedDimension rd:
                        Begin(w, "DIMENSION", e);
                        WriteDimension(w, rd.DimensionText, rd.Measurement, 0, rd.XLine1Point, rd.XLine2Point, rd.DimLinePoint, rd.TextPosition, rd.Rotation);
                        break;

                    case Dimension d:
                        Begin(w, "DIMENSION", e);   // radial / angular / ordinate: kept as a typed marker, the engine ignores them
                        WriteDimension(w, d.DimensionText, 0, 4, Point3d.Origin, Point3d.Origin, Point3d.Origin, d.TextPosition, 0);
                        break;

                    case Solid s:
                        Begin(w, "SOLID", e);
                        for (short i = 0; i < 4; i++)
                        {
                            w.WritePropertyName("corner" + (i + 1));
                            WritePoint(w, s.GetPointAt(i));
                        }
                        break;

                    case Spline sp:
                        Begin(w, "SPLINE", e);
                        w.WriteStartArray(sp.NumFitPoints > 0 ? "fitPoints" : "controlPoints");
                        if (sp.NumFitPoints > 0)
                            for (int i = 0; i < sp.NumFitPoints; i++) WritePoint(w, sp.GetFitPointAt(i));
                        else
                            for (int i = 0; i < sp.NumControlPoints; i++) WritePoint(w, sp.GetControlPointAt(i));
                        w.WriteEndArray();
                        break;

                    case Leader ld:
                        Begin(w, "LEADER", e);
                        w.WriteStartArray("vertices");
                        for (int i = 0; i < ld.NumVertices; i++) WritePoint(w, ld.VertexAt(i));
                        w.WriteEndArray();
                        break;

                    case Solid3d:
                        Begin(w, "3DSOLID", e);   // counted by the engine, geometry is not read (same limit as before)
                        break;

                    case DBPoint pt:
                        Begin(w, "POINT", e);
                        w.WritePropertyName("position"); WritePoint(w, pt.Position);
                        break;

                    default:
                        Begin(w, e.GetType().Name.ToUpperInvariant(), e);
                        break;
                }
                w.WriteEndObject();
                return true;
            }
            catch (Exception)
            {
                return false;   // one unreadable object must never lose the whole drawing
            }
        }

        private static string BlockName(Transaction tr, BlockReference br)
        {
            // Anonymous blocks (*U..., dynamic blocks) hold the geometry that is actually drawn, so use the instance's own record.
            var rec = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
            return rec.Name;
        }

        private static void WriteDimension(Utf8JsonWriter w, string? text, double measurement, int type, Point3d p1, Point3d p2, Point3d dimLine, Point3d textPos, double rotation)
        {
            w.WriteString("text", text ?? "");
            w.WriteNumber("measurement", R(measurement));
            w.WriteNumber("dimensionType", type);
            w.WritePropertyName("subDefinitionPoint1"); WritePoint(w, p1);
            w.WritePropertyName("subDefinitionPoint2"); WritePoint(w, p2);
            w.WritePropertyName("definitionPoint"); WritePoint(w, dimLine);
            w.WritePropertyName("textPoint"); WritePoint(w, textPos);
            w.WriteNumber("rotationAngle", R(rotation));
        }

        private static void WriteHatchPaths(Utf8JsonWriter w, Hatch h)
        {
            w.WriteStartArray("boundaryPaths");
            int n = 0;
            try { n = h.NumberOfLoops; } catch { }
            for (int i = 0; i < n; i++)
            {
                HatchLoop loop;
                try { loop = h.GetLoopAt(i); } catch { continue; }
                w.WriteStartObject();
                if (loop.IsPolyline)
                {
                    w.WriteStartArray("vertices");
                    foreach (BulgeVertex bv in loop.Polyline)
                        WriteVertex(w, bv.Vertex.X, bv.Vertex.Y, bv.Bulge);
                    w.WriteEndArray();
                }
                else
                {
                    w.WriteStartArray("edges");
                    foreach (Curve2d c in loop.Curves)
                        WriteHatchEdge(w, c);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        private static void WriteHatchEdge(Utf8JsonWriter w, Curve2d c)
        {
            w.WriteStartObject();
            switch (c)
            {
                case LineSegment2d ls:
                    w.WriteNumber("type", 1);
                    w.WritePropertyName("start"); WritePoint2(w, ls.StartPoint);
                    w.WritePropertyName("end"); WritePoint2(w, ls.EndPoint);
                    break;
                case CircularArc2d ca:
                    w.WriteNumber("type", 2);
                    w.WritePropertyName("center"); WritePoint2(w, ca.Center);
                    w.WriteNumber("radius", R(ca.Radius));
                    w.WriteNumber("startAngle", R(ca.StartAngle));
                    w.WriteNumber("endAngle", R(ca.EndAngle));
                    w.WriteBoolean("isCCW", !ca.IsClockWise);
                    break;
                case EllipticalArc2d ea:
                    w.WriteNumber("type", 3);
                    w.WritePropertyName("center"); WritePoint2(w, ea.Center);
                    w.WritePropertyName("end");
                    WritePoint2(w, new Point2d(ea.MajorAxis.X * ea.MajorRadius, ea.MajorAxis.Y * ea.MajorRadius));
                    w.WriteNumber("minorToMajorRatio", ea.MajorRadius > 1e-12 ? ea.MinorRadius / ea.MajorRadius : 1.0);
                    w.WriteNumber("startAngle", R(ea.StartAngle));
                    w.WriteNumber("endAngle", R(ea.EndAngle));
                    break;
                default:
                    w.WriteNumber("type", 4);   // splines and anything else: a sampled polyline
                    w.WriteStartArray("fitPoints");
                    foreach (var p in c.GetSamplePoints(24)) WritePoint2(w, p);
                    w.WriteEndArray();
                    break;
            }
            w.WriteEndObject();
        }

        // ------------------------------------------------------------------------------------------------ primitives
        private static double R(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : Math.Round(v, 5);

        private static void WritePoint(Utf8JsonWriter w, Point3d p)
        {
            w.WriteStartArray();
            w.WriteNumberValue(R(p.X));
            w.WriteNumberValue(R(p.Y));
            w.WriteNumberValue(R(p.Z));
            w.WriteEndArray();
        }

        private static void WritePoint2(Utf8JsonWriter w, Point2d p)
        {
            w.WriteStartArray();
            w.WriteNumberValue(R(p.X));
            w.WriteNumberValue(R(p.Y));
            w.WriteEndArray();
        }

        private static void WriteVertex(Utf8JsonWriter w, double x, double y, double bulge)
        {
            w.WriteStartArray();
            w.WriteNumberValue(R(x));
            w.WriteNumberValue(R(y));
            w.WriteNumberValue(R(bulge));
            w.WriteEndArray();
        }
    }
}
