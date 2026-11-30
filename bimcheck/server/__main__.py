"""``python -m bimcheck.server [--host 127.0.0.1] [--port 8765] [--data DIR] [--parent-pid PID]``"""
import argparse
import os
import sys
import threading
import time


def _watch_parent(pid: int) -> None:
    """Exit when the process that started us (AutoCAD) is gone, so a crash never leaves an engine running."""
    def alive() -> bool:
        if sys.platform == "win32":
            import ctypes
            k32 = ctypes.windll.kernel32
            h = k32.OpenProcess(0x00100000, False, pid)   # SYNCHRONIZE
            if not h:
                return False
            try:
                return k32.WaitForSingleObject(h, 0) == 0x102   # WAIT_TIMEOUT: still running
            finally:
                k32.CloseHandle(h)
        try:
            os.kill(pid, 0)
            return True
        except OSError:
            return False

    def loop() -> None:
        while alive():
            time.sleep(2.0)
        os._exit(0)

    threading.Thread(target=loop, name="parent-watch", daemon=True).start()


def main() -> None:
    ap = argparse.ArgumentParser(prog="bimcheck.server")
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=8765)
    ap.add_argument("--data", help="data directory (default ./data)")
    ap.add_argument("--parent-pid", type=int, help="stop when this process exits (used by the AutoCAD plugin)")
    a = ap.parse_args()
    if a.data:
        os.environ["BIMCHECK_DATA"] = a.data
    if a.parent_pid:
        _watch_parent(a.parent_pid)
    import uvicorn
    uvicorn.run("bimcheck.server.app:app", host=a.host, port=a.port, log_level="info")


if __name__ == "__main__":
    main()
