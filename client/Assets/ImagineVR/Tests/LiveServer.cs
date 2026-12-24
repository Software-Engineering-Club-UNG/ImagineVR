using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The real server (openrouter-api) in a process of its own on a port of this machine, with scripted stand-ins for
    /// the model and the ears: see openrouter-api/tests/live_server.py. It needs `uv` (or IMAGINE_TEST_PYTHON, a python
    /// that has openrouter-api/requirements.txt). Without one a test that asks for it fails: it is not skipped.
    /// </summary>
    public sealed class LiveServer : IDisposable
    {
        public const string Token = "live-test";

        public string Url => "http://127.0.0.1:" + _port;
        /// <summary>The python that serves, which with `uv` is not the process that was started.</summary>
        public int Pid { get; private set; }

        readonly string _script, _heard;
        readonly StringBuilder _log = new StringBuilder();
        Process _process;
        int _port;
        string _up;

        public LiveServer(string folder)
        {
            Directory.CreateDirectory(folder);
            _script = Path.Combine(folder, "script.json");
            _heard = Path.Combine(folder, "heard.ndjson");
        }

        /// <summary>What the model is to answer from now on: see live_server.py.</summary>
        public void Script(Dictionary<string, object> script) => File.WriteAllText(_script, MiniJson.Serialize(script));

        /// <summary>Every call of the model so far, oldest first: "who" was asked and the "content" it was told.</summary>
        public List<Dictionary<string, object>> Heard()
        {
            var all = new List<Dictionary<string, object>>();
            if (File.Exists(_heard)) foreach (string line in File.ReadAllLines(_heard)) all.Add(MiniJson.ParseObject(line));
            return all;
        }

        /// <summary>What the server has logged, over all the times it was started.</summary>
        public string Log { get { lock (_log) return _log.ToString(); } }

        /// <summary>It is serving. False while it is starting; an error when it cannot.</summary>
        public bool Up
        {
            get
            {
                string up;
                lock (_log) up = _up;
                if (up == null)
                {
                    if (_process.HasExited) throw new InvalidOperationException("the test server did not start:\n" + Tail());
                    return false;
                }
                var said = MiniJson.ParseObject(up);
                _port = Convert.ToInt32(said["port"]);
                Pid = Convert.ToInt32(said["pid"]);
                return true;
            }
        }

        public string Tail()
        {
            string log = Log;
            return log.Length > 3000 ? log.Substring(log.Length - 3000) : log;
        }

        /// <summary>Starts it, on the port it had before if it was started before. Wait until it is `Up`.</summary>
        public void Start(int maxSeconds = 600)
        {
            string api = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "openrouter-api"));
            string python = Environment.GetEnvironmentVariable("IMAGINE_TEST_PYTHON");
            var args = new StringBuilder();
            var start = new ProcessStartInfo
            {
                WorkingDirectory = api, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            if (!string.IsNullOrEmpty(python)) start.FileName = python;
            else
            {
                start.FileName = Uv();
                args.Append("run --no-project --python 3.13 --with-requirements requirements.txt python ");
            }
            args.Append("-u tests/live_server.py --script \"").Append(_script).Append("\" --heard \"").Append(_heard)
                .Append("\" --port ").Append(_port).Append(" --max-seconds ").Append(maxSeconds);
            start.Arguments = args.ToString();
            lock (_log) _up = null;
            _process = new Process { StartInfo = start };
            _process.OutputDataReceived += (_, e) => Take(e.Data);
            _process.ErrorDataReceived += (_, e) => Take(e.Data);
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        void Take(string line)
        {
            if (line == null) return;
            lock (_log)
            {
                if (line.StartsWith("{\"port\"", StringComparison.Ordinal)) _up = line;
                else _log.AppendLine(line);
            }
        }

        static string Uv()
        {
            string name = Application.platform == RuntimePlatform.WindowsEditor ? "uv.exe" : "uv";
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var folders = new List<string>((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
            // an editor opened from the Hub does not have the shell's PATH
            folders.AddRange(new[] { "/opt/homebrew/bin", "/usr/local/bin", Path.Combine(home, ".local", "bin") });
            foreach (string folder in folders)
                if (folder.Length > 0 && File.Exists(Path.Combine(folder, name))) return Path.Combine(folder, name);
            throw new InvalidOperationException("the live test needs `uv` (https://docs.astral.sh/uv) on the PATH, or IMAGINE_TEST_PYTHON");
        }

        /// <summary>Stops it, and only it: its input is closed, and if that is not enough the processes are ended by their numbers.</summary>
        public void Stop()
        {
            if (_process == null) return;
            try { _process.StandardInput.Close(); } catch (Exception) { /* gone already */ }
            if (!_process.WaitForExit(5000))
            {
                Kill(Pid);
                try { _process.Kill(); } catch (Exception) { /* gone meanwhile */ }
                _process.WaitForExit(5000);
            }
            _process.Dispose();
            _process = null;
        }

        static void Kill(int pid)
        {
            if (pid > 0 && Running(pid)) try { Process.GetProcessById(pid).Kill(); } catch (Exception) { /* gone meanwhile */ }
        }

        public static bool Running(int pid)
        {
            try { return !Process.GetProcessById(pid).HasExited; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        public void Dispose() => Stop();
    }
}
