"""Civil 3D MCP server: lets Claude run C# inside a running Civil 3D through the Civil 3D MCP Bridge plug-in.

Run:  uv run server.py   (Claude Desktop starts it for you once it's in claude_desktop_config.json)

Works with Civil 3D 2020 to 2027. The running Civil 3D writes its port and token to %APPDATA%\\Civil3DMcpBridge,
and this server reads them from there.
"""
import json
import os
import socket

try:  # MCP Python SDK 2.x name
    from mcp.server import MCPServer
except ImportError:  # SDK 1.x name
    from mcp.server.fastmcp import FastMCP as MCPServer

mcp = MCPServer("civil3d", instructions=(
    "Call c3d_status first. It shows the open drawings and which C# version scripts must use. Then use "
    "c3d_exec_csharp to read or change the drawing with the Civil 3D and AutoCAD .NET API. Read before you "
    "write, open your own transaction for changes, and report what changed."))

DIR = os.path.join(os.environ.get("APPDATA", ""), "Civil3DMcpBridge")
NOT_RUNNING = ("Cannot reach Civil 3D. Open Civil 3D (the Civil3DMcpBridge plug-in loads by itself; type MCPBRIDGE "
               "in Civil 3D to check). If that command is unknown, run the installer again and restart Civil 3D.")


def _call(msg, timeout):
    try:
        with open(os.path.join(DIR, "port.txt")) as f:
            port = int(f.read().strip())
        with open(os.path.join(DIR, "token.txt")) as f:
            token = f.read().strip()
    except (OSError, ValueError):
        return {"error": NOT_RUNNING}
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=min(timeout, 5)) as s:
            s.settimeout(timeout)
            s.sendall((json.dumps(dict(msg, token=token)) + "\n").encode("utf-8"))
            buf = b""
            while not buf.endswith(b"\n"):
                chunk = s.recv(65536)
                if not chunk:
                    break
                buf += chunk
        return json.loads(buf.decode("utf-8"))
    except socket.timeout:
        return {"error": "Civil 3D did not answer in time. It may be busy with a command or showing a dialog."}
    except (OSError, ValueError):
        return {"error": NOT_RUNNING}


@mcp.tool()
def c3d_status() -> dict:
    """Check the connection to Civil 3D: bridge version, AutoCAD version, whether the Civil 3D API is loaded,
    the C# version scripts must use, open drawings and any running job. Call this first."""
    return _call({"op": "status"}, 10)


@mcp.tool()
def c3d_exec_csharp(code: str, args: dict | None = None, members: str | None = None,
                    usings: list[str] | None = None, wait: float = 50) -> dict:
    """Run C# inside the live Civil 3D process on the main thread, with the active drawing locked.
    `code` is the BODY of:
        public static object Run(Document doc, Database db, Editor ed, Dictionary<string,object> args, StringBuilder log)
    Return numbers, strings, lists or dictionaries; an ObjectId comes back as its handle and a Point3d as [x, y, z].
    Write progress with log.AppendLine(...). `members` is optional extra code placed in the same class.
    Already imported: System, System.Collections(.Generic), System.Linq, System.Text, System.IO,
    Autodesk.AutoCAD.ApplicationServices / DatabaseServices / EditorInput / Geometry / Runtime, Autodesk.Civil,
    Autodesk.Civil.ApplicationServices, and the alias C3D = Autodesk.Civil.DatabaseServices (so C3D.Alignment,
    C3D.TinSurface, C3D.CogoPoint, C3D.Profile, C3D.Corridor, C3D.Network). Get the Civil document with
    CivilApplication.ActiveDocument. Add more namespaces with `usings`.
    Helpers: S/D/I/B/L(args, key[, default]) read an argument as string/double/long/bool/list.
    Open transactions yourself: using (var tr = db.TransactionManager.StartTransaction()) { ...; tr.Commit(); }
    Civil 3D 2024 and older compile scripts as C# 5 (c3d_status says which): no ?. , no $"" strings, no 'out var'.
    If the work is not finished within `wait` seconds the reply is {pending: true, job: id}; poll with c3d_job."""
    return _call({"op": "exec", "code": code, "args": args or {}, "members": members, "usings": usings or [],
                  "wait": wait}, wait + 15)


@mcp.tool()
def c3d_job(job: str) -> dict:
    """State, log and (when finished) result of a c3d_exec_csharp job that was still running."""
    return _call({"op": "job", "job": job}, 15)


if __name__ == "__main__":
    mcp.run()
