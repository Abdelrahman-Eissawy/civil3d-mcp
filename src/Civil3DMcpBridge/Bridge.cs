// Civil 3D MCP Bridge: a small plug-in that lets a local MCP server (and so Claude) run C# inside Civil 3D.
// It listens on 127.0.0.1 only and needs a token that is stored in your own user profile:
//   %APPDATA%\Civil3DMcpBridge\port.txt, token.txt, bridge.log
// The Civil 3D namespaces are added to scripts when the Civil 3D API is loaded.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(Civil3DMcpBridge.Bridge))]
[assembly: CommandClass(typeof(Civil3DMcpBridge.Bridge))]

namespace Civil3DMcpBridge
{
    public class Job
    {
        public string Id; public string Code; public string Members; public string[] Usings; public Dictionary<string, object> Args;
        public string State = "queued"; public object Result; public string Error; public StringBuilder Log = new StringBuilder();
        public DateTime Started; public double Secs; public ManualResetEventSlim Done = new ManualResetEventSlim(false);
    }

    public class Bridge : IExtensionApplication
    {
        public const string Version = "1.0.0";
        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Civil3DMcpBridge");
        static readonly ConcurrentQueue<Job> Queue = new ConcurrentQueue<Job>();
        static readonly ConcurrentDictionary<string, Job> Jobs = new ConcurrentDictionary<string, Job>();
        static TcpListener _tl; static string _token; static int _port; static Job _current;
        static System.Windows.Forms.Control _invoker;

        public void Initialize()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var tf = Path.Combine(Dir, "token.txt");
                if (!File.Exists(tf)) File.WriteAllText(tf, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
                _token = File.ReadAllText(tf).Trim();
                _invoker = new System.Windows.Forms.Control();
                _invoker.CreateControl();
                var h = _invoker.Handle;   // creates the window handle on AutoCAD's main thread
                AcApp.Idle += (s, e) => Pump();
                for (int p = 47900; p < 47940; p++)
                {
                    try { _tl = new TcpListener(IPAddress.Loopback, p); _tl.Start(); _port = p; break; }
                    catch { _tl = null; }
                }
                if (_tl == null) { Log("No free port between 47900 and 47939"); Msg("Civil 3D MCP Bridge: no free port."); return; }
                File.WriteAllText(Path.Combine(Dir, "port.txt"), _port.ToString());
                new Thread(Loop) { IsBackground = true, Name = "Civil3DMcpBridge" }.Start();
                Log("Bridge " + Version + " started on 127.0.0.1:" + _port + " | AutoCAD " + AcApp.Version);
                Msg("Civil 3D MCP Bridge " + Version + " listening on 127.0.0.1:" + _port);
            }
            catch (System.Exception ex) { Log("init failed: " + ex); Msg("Civil 3D MCP Bridge failed to start: " + ex.Message); }
        }

        public void Terminate()
        {
            var tl = _tl; _tl = null;
            try { if (tl != null) tl.Stop(); } catch { }
            try { File.Delete(Path.Combine(Dir, "port.txt")); } catch { }
        }

        [CommandMethod("MCPBRIDGE")]
        public static void StatusCommand()
        {
            Msg("Civil 3D MCP Bridge " + Version + (_tl != null ? " listening on 127.0.0.1:" + _port : " NOT listening"));
        }

        static void Msg(string s)
        {
            try { var d = AcApp.DocumentManager.MdiActiveDocument; if (d != null) d.Editor.WriteMessage("\n" + s + "\n"); } catch { }
        }
        static void Log(string s)
        {
            try { File.AppendAllText(Path.Combine(Dir, "bridge.log"), DateTime.Now.ToString("s") + " " + s + Environment.NewLine); } catch { }
        }

        static void Loop()
        {
            while (_tl != null)
            {
                try { var c = _tl.AcceptTcpClient(); ThreadPool.QueueUserWorkItem(_ => Serve(c)); }
                catch { if (_tl == null) break; }
            }
        }

        static void Serve(TcpClient c)
        {
            using (c)
            using (var ns = c.GetStream())
            using (var rd = new StreamReader(ns, new UTF8Encoding(false)))
            using (var wr = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true })
            {
                string reply;
                try
                {
                    var r = Json.Parse(rd.ReadLine());
                    object tk;
                    if (!r.TryGetValue("token", out tk) || (tk as string) != _token) reply = Err("bad token");
                    else reply = Handle(r);
                }
                catch (System.Exception ex) { reply = Err(ex.Message); }
                wr.WriteLine(reply);
            }
        }

        static string Err(string m) { return Json.Write(new Dictionary<string, object> { { "error", m } }); }
        static object Get(Dictionary<string, object> r, string k) { object v; return r.TryGetValue(k, out v) ? v : null; }
        static string Tail(string s) { return s.Length > 4000 ? s.Substring(s.Length - 4000) : s; }

        static string Handle(Dictionary<string, object> r)
        {
            var op = Get(r, "op") as string;
            if (op == "status")
            {
                var docs = new List<object>();
                try { foreach (Document d in AcApp.DocumentManager) docs.Add(d.Name); } catch { }
                var cur = _current;
                return Json.Write(new Dictionary<string, object> { { "bridge", Version }, { "port", _port }, { "acadVersion", AcApp.Version.ToString() },
                    { "civilLoaded", Compiler.CivilLoaded() }, { "csharp", Compiler.Language }, { "documents", docs },
                    { "busy", cur != null }, { "job", cur == null ? null : cur.Id }, { "queued", Queue.Count } });
            }
            if (op == "job")
            {
                Job j;
                if (!Jobs.TryGetValue(Get(r, "job") as string ?? "", out j)) return Err("unknown job");
                return JobJson(j);
            }
            if (op == "exec")
            {
                var j = new Job { Id = Guid.NewGuid().ToString("N").Substring(0, 12), Code = Get(r, "code") as string ?? "", Members = Get(r, "members") as string };
                var us = Get(r, "usings") as List<object>;
                if (us != null) j.Usings = us.Select(x => x == null ? null : x.ToString()).ToArray();
                j.Args = Get(r, "args") as Dictionary<string, object> ?? new Dictionary<string, object>();
                double wait = 50; var w = Get(r, "wait"); if (w != null) wait = Convert.ToDouble(w);
                Jobs[j.Id] = j; Queue.Enqueue(j);
                Wake();
                j.Done.Wait(TimeSpan.FromSeconds(Math.Max(0, wait)));
                if (!j.Done.IsSet) return Json.Write(new Dictionary<string, object> { { "pending", true }, { "job", j.Id }, { "log", Tail(j.Log.ToString()) },
                    { "note", "Still running, or Civil 3D is busy with a command or a dialog. Poll with c3d_job." } });
                return JobJson(j);
            }
            return Err("unknown op");
        }

        static string JobJson(Job j)
        {
            var d = new Dictionary<string, object> { { "job", j.Id }, { "state", j.State }, { "secs", Math.Round(j.Secs, 1) }, { "log", Tail(j.Log.ToString()) } };
            if (j.Error != null) d["error"] = j.Error;
            if (j.State == "done") d["result"] = Plain(j.Result, 0);
            try { return Json.Write(d); } catch (System.Exception ex) { d["result"] = "could not serialize the result: " + ex.Message; return Json.Write(d); }
        }

        static object Plain(object o, int depth)
        {
            if (o == null) return null;
            if (depth > 10) return o.ToString();
            if (o is string || o is bool || o is int || o is long) return o;
            if (o is double) { var v = (double)o; return double.IsNaN(v) || double.IsInfinity(v) ? null : o; }
            if (o is float || o is decimal || o is short || o is byte || o is uint) return Convert.ToDouble(o);
            if (o is ObjectId) { var id = (ObjectId)o; return id.IsNull ? "" : id.Handle.ToString(); }
            if (o is Handle) return o.ToString();
            if (o is Point3d) { var p = (Point3d)o; return new List<object> { p.X, p.Y, p.Z }; }
            if (o is Point2d) { var p = (Point2d)o; return new List<object> { p.X, p.Y }; }
            if (o is IDictionary) { var r = new Dictionary<string, object>(); foreach (DictionaryEntry kv in (IDictionary)o) r[Convert.ToString(kv.Key)] = Plain(kv.Value, depth + 1); return r; }
            if (o is IEnumerable) { var r = new List<object>(); foreach (var x in (IEnumerable)o) r.Add(Plain(x, depth + 1)); return r; }
            return o.ToString();
        }

        static void Wake()
        {
            try { if (_invoker != null && _invoker.IsHandleCreated) _invoker.BeginInvoke(new Action(Pump)); }
            catch (System.Exception ex) { Log("wake: " + ex.Message); }
        }

        static int _pumping;
        static void Pump()
        {
            if (Queue.IsEmpty) return;
            if (Interlocked.Exchange(ref _pumping, 1) == 1) return;
            try
            {
                Job j;
                while (Queue.TryDequeue(out j))
                {
                    _current = j; j.State = "running"; j.Started = DateTime.Now;
                    try { j.Result = Run(j); j.State = "done"; }
                    catch (TargetInvocationException tie) { j.State = "error"; j.Error = (tie.InnerException ?? tie).ToString(); }
                    catch (System.Exception ex) { j.State = "error"; j.Error = ex.Message; }
                    j.Secs = (DateTime.Now - j.Started).TotalSeconds;
                    _current = null; j.Done.Set();
                    Log("job " + j.Id + " " + j.State + " " + Math.Round(j.Secs, 1) + "s");
                }
                if (Jobs.Count > 200) foreach (var old in Jobs.Values.Where(x => x.Done.IsSet).OrderBy(x => x.Started).Take(100)) { Job gone; Jobs.TryRemove(old.Id, out gone); }
            }
            finally { Interlocked.Exchange(ref _pumping, 0); }
        }

        static object Run(Job j)
        {
            var mi = Compiler.Compile(j.Code, j.Members, j.Usings);
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return mi.Invoke(null, new object[] { null, null, null, j.Args, j.Log });
            using (doc.LockDocument())
                return mi.Invoke(null, new object[] { doc, doc.Database, doc.Editor, j.Args, j.Log });
        }
    }
}
