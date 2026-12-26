using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>Which program the service is. There are two places for it, and nothing else decides: no search, and no guess.</summary>
    public static class ServiceProgram
    {
        /// <summary>A developer names the program after this on the command line: one file, which is started with no arguments (scripts/service.sh).</summary>
        public const string Named = "-imagineService";

        /// <summary>Where it is packed in the app's bundle, from its `Contents`: an app within the app, which can be signed by itself (#303).</summary>
        public const string Packed = "Helpers/ImagineVR Service.app/Contents/MacOS/ImagineVR Service";

        /// <summary>The program, or null and why there is none. `contents`: that of the bundle, or null where there is none.</summary>
        public static string Find(string[] arguments, string contents, out string why)
        {
            why = null;
            int at = Array.IndexOf(arguments, Named);
            if (at >= 0)
            {
                string named = at + 1 < arguments.Length ? arguments[at + 1] : "";
                if (named != "" && File.Exists(named)) return Path.GetFullPath(named);
                why = "The program that the command line names for the service isn't there" + (named == "" ? "." : ": " + named);
                return null;
            }
            string packed = contents != null ? Path.Combine(contents, Packed) : null;
            if (packed != null && File.Exists(packed)) return packed;
            why = "The part of ImagineVR that builds and listens is not in this copy. You can look around, and nothing can be built.";
            return null;
        }
    }

    /// <summary>One start of the service, as far as the app needs to know. None of it waits, so it can be asked in every frame. A test plays one of its own.</summary>
    public interface IServiceProcess
    {
        /// <summary>The one line that it answers with, or null as long as it hasn't come.</summary>
        string Said { get; }
        /// <summary>The code it ended with, or null as long as it runs. What it said is there by then.</summary>
        int? Ended { get; }
        /// <summary>Closes its input, which tells it to go.</summary>
        void LetGo();
        /// <summary>For one that didn't go.</summary>
        void Kill();
    }

    /// <summary>
    /// The real one: a child of this process, with the hello on its input and nothing in its arguments or environment. It is started and read on a
    /// thread of its own. It is ended by the object that started it and by nothing else, so it can never be another's.
    /// </summary>
    public sealed class ServiceProcess : IServiceProcess
    {
        const int LongestLine = 65536;

        volatile Process _process;
        volatile string _said;
        volatile bool _letGo, _read, _never;

        public ServiceProcess(string program, string hello)
        {
            new Thread(() => Run(program, hello)) { IsBackground = true, Name = "ImagineVR service" }.Start();
        }

        public string Said => _said;

        public int? Ended
        {
            get
            {
                if (_never) return -1;
                Process process = _process;
                return process != null && _read && process.HasExited ? process.ExitCode : (int?)null;
            }
        }

        void Run(string program, string hello)
        {
            Stream output;
            try
            {
                if (_letGo) { _never = true; return; }
                // Not in the folder that the app lies in, where Unity is: of the Desktop, Documents and Downloads the Mac first asks whoever sits there, and the service would hang on its first step until they answer
                var process = new Process { StartInfo = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = "/" } };
                process.Start();
                output = process.StandardOutput.BaseStream;
                _process = process;
            }
            catch (Exception e)     // it is no program, or may not be run
            {
                UnityEngine.Debug.LogWarning("The service could not be started: " + e.GetType().Name);
                _never = true;
                return;
            }
            try
            {
                byte[] line = Encoding.UTF8.GetBytes(hello + "\n");
                Stream input = _process.StandardInput.BaseStream;
                input.Write(line, 0, line.Length);
                input.Flush();
            }
            catch (Exception) { /* it has gone already, and how is seen by its code */ }
            if (_letGo) Close();        // it was told to go before there was anybody to tell
            try
            {
                var line = new MemoryStream();
                for (int b = output.ReadByte(); b >= 0 && b != '\n' && line.Length < LongestLine; b = output.ReadByte()) line.WriteByte((byte)b);
                if (line.Length > 0) _said = Encoding.UTF8.GetString(line.ToArray());
                _read = true;
                var rest = new byte[4096];      // there should be none, and a full pipe would stop it
                while (output.Read(rest, 0, rest.Length) > 0) { }
            }
            catch (Exception) { /* its output is gone, and so is it */ }
            finally { _read = true; }
        }

        public void LetGo()
        {
            _letGo = true;
            if (_process != null) Close();
        }

        void Close()
        {
            try { _process.StandardInput.BaseStream.Close(); }
            catch (Exception) { /* closed already */ }
        }

        public void Kill()
        {
            try { _process?.Kill(); }
            catch (Exception) { /* gone meanwhile */ }
        }
    }
}
