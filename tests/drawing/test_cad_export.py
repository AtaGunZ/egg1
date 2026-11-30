"""AutoCAD plugin export: handles flow from the drawing through the drawing model into findings."""
import json
import os

import pytest

from bimcheck.engine import run_check
from bimcheck.ingest.drawing import extract_drawing_model
from bimcheck.ingest.drawing.reader import load_cad_export, load_drawing, run_bridge

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
MIMARI = os.path.join(ROOT, "samples", "mimari-onayli.dwg")


def _export(tmp_path, entities, layers=("duvar",)):
    d = {"bridge_version": 1, "producer": "autocad-plugin", "drawing_name": "plan.dwg", "dwg_version": "AC1032", "header": {"INSUNITS": 6},
         "layers": [{"name": n} for n in layers], "blocks": {}, "modelspace": entities}
    p = tmp_path / "plan.json"
    p.write_text(json.dumps(d), encoding="utf-8")
    return p


def test_export_loader_keeps_handles(tmp_path):
    p = _export(tmp_path, [
        {"type": "LINE", "layer": "duvar", "handle": "1A2", "startPoint": [0, 0, 0], "endPoint": [5, 0, 0]},
        {"type": "TEXT", "layer": "duvar", "handle": "1A3", "text": "SALON", "startPoint": [1, 1, 0], "textHeight": 0.2, "rotation": 0},
    ])
    raw = load_drawing(p)
    assert raw.file == "plan.dwg"
    assert [e["hd"] for e in raw.entities] == ["1A2", "1A3"]


def test_export_loader_rejects_other_json(tmp_path):
    p = tmp_path / "x.json"
    p.write_text('{"hello": 1}')
    with pytest.raises(ValueError):
        load_cad_export(p)


def test_dxf_entities_have_handles(tmp_path):
    import ezdxf
    doc = ezdxf.new("R2010")
    doc.modelspace().add_line((0, 0), (5, 0), dxfattribs={"layer": "0"})
    doc.modelspace().add_text("SALON", dxfattribs={"insert": (1, 1), "height": 0.2})
    p = tmp_path / "t.dxf"
    doc.saveas(p)
    from bimcheck.ingest.drawing.reader import load_dxf
    raw = load_dxf(p)
    assert len(raw.entities) == 2 and all(e.get("hd") for e in raw.entities)


def test_findings_get_element_handles_for_rooms_and_parcel():
    dm = {"schema_version": "1", "source": {"kind": "dwg", "unit_scale_to_m": 1.0}, "layers": [], "views": [],
          "parcel": {"polygon": [[0, 0], [20, 0], [20, 30], [0, 30]], "area": 600.0, "handles": ["P1", "P2"], "view_id": "v1"},
          "footprint": {"polygon": [[5, 5], [15, 5], [15, 15], [5, 15]], "area": 100.0, "handles": ["F1"], "view_id": "v1", "confidence": 0.7},
          "rooms": [{"id": "r1", "view_id": "v1", "name": "SALON", "usage": "living_room", "polygon": [[5, 5], [8, 5], [8, 7], [5, 7]],
                     "area": 6.0, "labelled_area": 6.0, "min_width": 2.0, "label_point": [6, 6], "confidence": 0.9, "handles": ["R1", "R1A"]}],
          "walls": [], "doors": [], "windows": [], "stairs": [], "dimensions": [], "levels": [], "texts": [], "warnings": []}
    res = run_check(None, dm, {"parcel_area": 600.0, "taks": 0.4})
    by_id = {f["id"]: f for f in res["findings"]}
    assert all("element_handles" in f for f in res["findings"])
    handles = {h for f in res["findings"] for h in f["element_handles"]}
    assert {"P1", "F1"} <= handles
    rooms = [f for f in res["findings"] if f["id"].split(":", 1)[-1].startswith("dm:r1") and f["status"] != "not_applicable"]
    assert rooms and all(f["element_handles"] == ["R1", "R1A"] for f in rooms)
    assert by_id  # sanity


@pytest.mark.slow
@pytest.mark.skipif(not os.path.exists(MIMARI), reason="sample DWG not in the repository")
def test_plugin_export_matches_dwg_route_and_carries_handles(tmp_path):
    d = json.load(open(run_bridge(MIMARI)))
    n = 0
    for e in d["modelspace"]:
        n += 1
        e["handle"] = f"{0x100 + n:X}"
    for b in d["blocks"].values():
        for e in b["entities"]:
            n += 1
            e["handle"] = f"{0x100 + n:X}"
    p = tmp_path / "mimari.json"
    p.write_text(json.dumps(d))
    base = extract_drawing_model(MIMARI)
    live = extract_drawing_model(str(p))
    assert live["parcel"]["area"] == base["parcel"]["area"]
    assert live["footprint"]["area"] == base["footprint"]["area"]
    assert len(live["rooms"]) == len(base["rooms"])
    assert live["parcel"]["handles"] and live["footprint"]["handles"]
    assert sum(1 for r in live["rooms"] if r["handles"]) == len(live["rooms"])
    assert not base["parcel"]["handles"]  # the LibreDWG route has none
