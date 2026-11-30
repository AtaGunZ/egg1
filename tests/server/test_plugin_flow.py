"""The AutoCAD plugin's whole round trip against the real engine: create project, upload the live export, read findings with handles."""
import json
import os
import sys

import pytest
from fastapi.testclient import TestClient

from bimcheck.ingest.drawing.reader import run_bridge
from bimcheck.server.app import create_app

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
MIMARI = os.path.join(ROOT, "samples", "mimari-onayli.dwg")


def _export_bytes():
    d = json.load(open(run_bridge(MIMARI)))
    n = 0
    for e in d["modelspace"]:
        n += 1
        e["handle"] = f"{0x100 + n:X}"
    for b in d["blocks"].values():
        for e in b["entities"]:
            n += 1
            e["handle"] = f"{0x100 + n:X}"
    d["drawing_name"] = "mimari-onayli.dwg"
    return json.dumps(d).encode()


@pytest.mark.slow
@pytest.mark.skipif(not os.path.exists(MIMARI), reason="sample DWG not in the repository")
def test_plugin_round_trip(tmp_path):
    with TestClient(create_app(data_dir=tmp_path)) as c:
        pid = c.post("/api/projects", json={"name": "mimari-onayli"}).json()["id"]
        r = c.post(f"/api/projects/{pid}/drawing", files={"file": ("mimari-onayli.dwg.json", _export_bytes(), "application/json")})
        assert r.status_code == 200, r.text
        assert r.json()["summary"]["review"] > 0
        findings = c.get(f"/api/projects/{pid}/findings").json()["findings"]
        with_handles = [f for f in findings if f.get("element_handles")]
        assert with_handles, "findings must point back at drawing objects"
        assert all(h.isalnum() for f in with_handles for h in f["element_handles"])
        # re-upload (the next save in AutoCAD) keeps the project and its decisions
        r2 = c.post(f"/api/projects/{pid}/drawing", files={"file": ("mimari-onayli.dwg.json", _export_bytes(), "application/json")})
        assert r2.status_code == 200
        assert len(c.get("/api/projects").json()) == 1


def test_rejects_other_files(tmp_path):
    with TestClient(create_app(data_dir=tmp_path)) as c:
        pid = c.post("/api/projects", json={"name": "x"}).json()["id"]
        r = c.post(f"/api/projects/{pid}/drawing", files={"file": ("notes.txt", b"hello", "text/plain")})
        assert r.status_code == 400
        r = c.post(f"/api/projects/{pid}/drawing", files={"file": ("x.json", b'{"hello": 1}', "application/json")})
        assert r.status_code == 400
