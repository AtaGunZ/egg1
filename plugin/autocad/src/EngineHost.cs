using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace BimCheck.AutoCad
{
    /// <summary>
    /// Starts and owns the local BIMCheck engine (the Python server). Nothing leaves the machine: it listens on 127.0.0.1 only,
    /// on a free port, and stops when AutoCAD closes (or on its own if AutoCAD crashes: it is given our process id).
    /// </summary>
    internal static class EngineHost
    {
        private static readonly object Gate = new object();
        private static Process? _proc;
        private static string? _url;
        private static Task<string>? _starting;

        /// <summary>Base URL of a running engine, starting one if needed. Safe to call repeatedly and from any thread.</summary>
        public static Task<string> EnsureStartedAsync()
        {
            var cfg = Settings.Current.EngineUrl;
            if (!string.IsNullOrWhiteSpace(cfg)) return Task.FromResult(cfg!.TrimEnd('/'));
            lock (Gate)
            {
                if (_url != null && _proc is { HasExited: false }) return Task.FromResult(_url);
                _starting ??= Task.Run(StartAsync).ContinueWith(t => { lock (Gate) _starting = null; return t.GetAwaiter().GetResult(); });
                return _starting;
            }
        }

        /// <summary>Base URL of the running engine, or null when none is running (does not start one).</summary>
        public static string? CurrentUrl
        {
            get
            {
                var cfg = Settings.Current.EngineUrl;
                if (!string.IsNullOrWhiteSpace(cfg)) return cfg!.TrimEnd('/');
                lock (Gate) return _proc is { HasExited: false } ? _url : null;
            }
        }

        public static void Shutdown()
        {
            lock (Gate)
            {
                try { if (_proc is { HasExited: false }) _proc.Kill(); } catch { }
                _proc = null; _url = null;
            }
        }

        private static async Task<string> StartAsync()
        {
            var root = FindEngineRoot() ?? throw new InvalidOperationException(
                "The BIMCheck engine was not found. Reinstall the BIMCheck bundle, or set BIMCHECK_ENGINE_ROOT to the folder that contains 'bimcheck'.");
            var python = FindPython(root) ?? throw new InvalidOperationException(
                "Python 3.10+ was not found. Install it, or set \"PythonPath\" in %APPDATA%\\BimCheck\\settings.json.");

            int port = FreePort();
            Directory.CreateDirectory(Settings.DataDir);
            var psi = new ProcessStartInfo
            {
                FileName = python,
                Arguments = $"-m bimcheck.server --host 127.0.0.1 --port {port} --data \"{Settings.DataDir}\" --parent-pid {Process.GetCurrentProcess().Id}",
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.EnvironmentVariables["PYTHONPATH"] = root;
            psi.EnvironmentVariables["PYTHONUTF8"] = "1";
            var p = Process.Start(psi) ?? throw new InvalidOperationException("The BIMCheck engine could not be started.");
            var log = new System.Text.StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (log) { if (log.Length < 8000) log.AppendLine(e.Data); } };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) { if (log.Length < 8000) log.AppendLine(e.Data); } };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            var url = $"http://127.0.0.1:{port}";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline)
            {
                if (p.HasExited)
                    throw new InvalidOperationException("The BIMCheck engine stopped while starting:\n" + Tail(log));
                try
                {
                    var r = await http.GetAsync(url + "/api/health").ConfigureAwait(false);
                    if (r.StatusCode == HttpStatusCode.OK) break;
                }
                catch { /* not listening yet */ }
                await Task.Delay(300).ConfigureAwait(false);
            }
            if (DateTime.UtcNow >= deadline)
            {
                try { p.Kill(); } catch { }
                throw new TimeoutException("The BIMCheck engine did not start within 90 seconds:\n" + Tail(log));
            }
            lock (Gate) { _proc = p; _url = url; }
            return url;
        }

        private static string Tail(System.Text.StringBuilder log)
        {
            lock (log) { var s = log.ToString(); return s.Length > 1500 ? s.Substring(s.Length - 1500) : s; }
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        /// <summary>The folder holding the 'bimcheck' package: BIMCHECK_ENGINE_ROOT, then &lt;bundle&gt;\engine, then a repo checkout above the DLL.</summary>
        internal static string? FindEngineRoot()
        {
            var env = Environment.GetEnvironmentVariable("BIMCHECK_ENGINE_ROOT");
            if (!string.IsNullOrEmpty(env) && Directory.Exists(Path.Combine(env, "bimcheck"))) return env;
            var here = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            for (var d = here; d != null; d = Path.GetDirectoryName(d))
            {
                var bundled = Path.Combine(d, "engine");
                if (Directory.Exists(Path.Combine(bundled, "bimcheck"))) return bundled;
                if (Directory.Exists(Path.Combine(d, "bimcheck")) && File.Exists(Path.Combine(d, "pyproject.toml"))) return d;
            }
            return null;
        }

        private static string? FindPython(string engineRoot)
        {
            var cfg = Settings.Current.PythonPath;
            if (!string.IsNullOrEmpty(cfg) && File.Exists(cfg)) return cfg;
            var env = Environment.GetEnvironmentVariable("BIMCHECK_PYTHON");
            if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            var embedded = Path.Combine(engineRoot, "python", "python.exe");   // runtime shipped inside the bundle
            if (File.Exists(embedded)) return embedded;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try
                {
                    var c = Path.Combine(dir.Trim('"'), "python.exe");
                    if (File.Exists(c) && !c.Contains("WindowsApps")) return c;   // skip the Microsoft Store stub
                }
                catch { }
            }
            return null;
        }
    }
}
