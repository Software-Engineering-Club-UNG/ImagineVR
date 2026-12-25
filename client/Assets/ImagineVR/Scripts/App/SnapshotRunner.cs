using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ImagineVR
{
    /// <summary>
    /// Plays one or more scripts and saves pictures of each result from several directions, so
    /// worlds can be checked without a headset. In the editor it is started by
    /// ImagineVR.EditorTools.Snapshot; a built player starts it itself when run with -snapOut.
    ///
    /// Run it against a BUILD before trusting a change to how things are drawn. The editor keeps
    /// every shader variant and a build does not: for a whole day the editor's pictures showed
    /// forests that the headset never drew.
    ///
    /// Every script starts in an app of its own with empty storage of its own, so the order of a
    /// batch makes no difference and nobody's saved worlds are read or written. Beside the pictures
    /// at the asked times there is a `final` one, taken once the script has played and the world has
    /// stopped changing; the census goes with that. `manifest.ndjson` names what this run made, and
    /// scripts/check.sh believes nothing else.
    ///
    /// A picture is named for its script, time and yaw. Where two that were asked for would be named
    /// alike (`scene.ndjson` from two folders, yaws 10.1 and 10.2) the names say more; the census
    /// calls a script what its pictures do. What is asked for twice is taken once.
    /// </summary>
    public sealed partial class SnapshotRunner : MonoBehaviour
    {
        public string[] ScriptFiles = new string[0];
        public string OutputDir;
        public float[] Times = { 6f };
        public float[] Yaws = { 0f };
        public float Pitch = -4f;
        public int Width = 1280, Height = 720;
        public string Sheet = "";      // "category" or "category:page": lay the library out for inspection
        /// <summary>Tells this run's lines in the manifest from any other's.</summary>
        public string RunId = "";
        /// <summary>Longest a script may take to play, then longest the world may go on changing, in seconds.</summary>
        public float PlaybackLimit = 120f, SettleLimit = 60f;
        /// <summary>How long nothing may change before the world counts as settled.</summary>
        public float Calm = 1.5f;
        /// <summary>How the run ends. Null quits the editor or the player with the code.</summary>
        public System.Action<int> Exit;

        float _deadline;
        int _code, _scenes;
        bool _finished, _settled;
        string _dataRoot;
        readonly HashSet<string> _written = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);    // as a Mac's disk does
        Dictionary<float, string> _timeNames, _yawNames;
        readonly List<GameObject> _atStart = new List<GameObject>();

        bool _bare, _probe;

        /// <summary>Pictures are what this run was started for. Read once, by Startup, before anything else is done.</summary>
        public static bool Asked =>
#if UNITY_EDITOR
            UnityEditor.SessionState.GetBool("ImagineSnap.Active", false);
#else
            Arg("-snapOut", "").Length > 0;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        {
            ImagineApp.DataFolder = null;
            OfHost = false;
            if (Startup.Role != Role.Pictures) return;
            string scripts, output, times, yaws, run, sheet = "";
            float pitch;
            bool welcome, bare, probe;
#if UNITY_EDITOR
            UnityEditor.SessionState.SetBool("ImagineSnap.Active", false);
            scripts = UnityEditor.SessionState.GetString("ImagineSnap.Scripts", "");
            output = UnityEditor.SessionState.GetString("ImagineSnap.Out", "Snapshots");
            times = UnityEditor.SessionState.GetString("ImagineSnap.Times", "");
            yaws = UnityEditor.SessionState.GetString("ImagineSnap.Yaws", "");
            pitch = UnityEditor.SessionState.GetFloat("ImagineSnap.Pitch", -4f);
            sheet = UnityEditor.SessionState.GetString("ImagineSnap.Sheet", "");
            welcome = UnityEditor.SessionState.GetBool("ImagineSnap.Welcome", false);
            bare = UnityEditor.SessionState.GetBool("ImagineSnap.Bare", false);
            probe = UnityEditor.SessionState.GetBool("ImagineSnap.Probe", false);
            OfHost = UnityEditor.SessionState.GetBool("ImagineSnap.Host", false);
            run = UnityEditor.SessionState.GetString("ImagineSnap.Run", "");
#else
            output = Arg("-snapOut", "");
            scripts = Arg("-snapScripts", "");
            times = Arg("-snapTimes", "");
            yaws = Arg("-snapYaws", "");
            pitch = ParseList(Arg("-snapPitch", ""), new[] { -4f })[0];
            welcome = Arg("-snapWelcome", "0") == "1";
            bare = Arg("-snapBare", "0") == "1";
            probe = Arg("-snapProbe", "0") == "1";
            OfHost = Arg("-snapHost", "0") == "1";
            run = Arg("-snapRun", "");
#endif
            if (run.Length == 0) run = System.Guid.NewGuid().ToString("N");
            // before the app exists, and so before anything could read the player's settings or touch their saves
            if (!SetAside(output, run)) { Quit(1); return; }
            ImagineApp.Quiet = !welcome;
            var go = new GameObject("SnapshotRunner");
            DontDestroyOnLoad(go);
            SnapshotRunner r = go.AddComponent<SnapshotRunner>();
            r.ScriptFiles = scripts.Length > 0 ? scripts.Split(';') : new string[0];
            r.OutputDir = output;
            r.RunId = run;
            r.Times = ParseList(times, new[] { 6f });
            r.Yaws = ParseList(yaws, new[] { 0f });
            r.Pitch = pitch;
            r.Sheet = sheet;
            r._bare = bare;
            r._probe = probe;
        }

        static string Arg(string name, string fallback)
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == name) return args[i + 1];
            return fallback;
        }

        /// <summary>Gives the app a profile that only this run uses: settings, saved worlds, preferences, photos and logs. Empty, even when a run's id is used again.</summary>
        public static void Isolate(string output, string run)
        {
            ImagineApp.DataFolder = Path.Combine(Profile.Make(Path.GetFullPath(Path.Combine(output, "profile")), run), "scene0");
        }

        /// <summary>The same, or false where it cannot be done. The app may still wake before it is made to quit: then in a folder that is nobody's.</summary>
        public static bool SetAside(string output, string run)
        {
            try { Isolate(output, run); return true; }
            catch (System.Exception e)
            {
                ImagineApp.DataFolder = Path.Combine(Path.GetTempPath(), "imaginevr-refused-" + System.Guid.NewGuid().ToString("N"));
                Debug.LogError("Snapshot: refusing to run: " + e.Message);
                return false;
            }
        }

        static void Quit(int code)
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.Exit(code);
#else
            Application.Quit(code);
#endif
        }

        void Finish(int code)
        {
            if (_finished) return;
            _finished = true;
            _code = Mathf.Max(_code, code);
            Note("done", true, "code", (double)_code);
            Debug.Log("Snapshot: " + (_code == 0 ? "done" : "failed with code " + _code));
            if (Exit != null) Exit(_code);
            else Quit(_code);
        }

        /// <summary>One line of the manifest, given as name, value, name, value.</summary>
        void Note(params object[] keyValues)
        {
            var line = new Dictionary<string, object> { ["run"] = RunId };
            for (int i = 0; i + 1 < keyValues.Length; i += 2) line[(string)keyValues[i]] = keyValues[i + 1];
            File.AppendAllText(Path.Combine(OutputDir, "manifest.ndjson"), MiniJson.Serialize(line) + "\n");
        }

        void Start() { StartCoroutine(Guarded(Run())); }

        /// <summary>Runs a coroutine and those it yields, so that a fault anywhere ends the run at once and as a failure.</summary>
        IEnumerator Guarded(IEnumerator run)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(run);
            while (stack.Count > 0 && !_finished)
            {
                object next;
                try
                {
                    if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                    next = stack.Peek().Current;
                }
                catch (System.Exception e)
                {
                    Debug.LogException(e);
                    Finish(1);
                    yield break;
                }
                if (next is IEnumerator inner) stack.Push(inner);
                else yield return next;
            }
        }

        /// <summary>The values that the manifest, which keeps four places, can tell apart.</summary>
        static float[] Distinct(float[] values)
        {
            var seen = new HashSet<double>();
            var kept = new List<float>();
            foreach (float v in values) if (seen.Add(System.Math.Round((double)v, 4))) kept.Add(v);
            return kept.ToArray();
        }

        /// <summary>Each value as a file name writes it: briefly, or in full if another would read the same.</summary>
        static Dictionary<float, string> Labels(float[] values, string brief)
        {
            var alike = new Dictionary<string, int>();
            foreach (float v in values)
            {
                string label = v.ToString(brief, CultureInfo.InvariantCulture);
                alike[label] = alike.TryGetValue(label, out int n) ? n + 1 : 1;
            }
            var names = new Dictionary<float, string>();
            foreach (float v in values)
            {
                string label = v.ToString(brief, CultureInfo.InvariantCulture);
                names[v] = alike[label] == 1 ? label : v.ToString("0.####", CultureInfo.InvariantCulture);
            }
            return names;
        }

        /// <summary>
        /// What each script is called: its file's name. Those that share one take their folder's too, or a
        /// number made from the whole path if that does not tell them apart. The order they came in is no part of it.
        /// </summary>
        static Dictionary<string, string> Names(string[] scripts)
        {
            var sameFile = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
            foreach (string file in scripts)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                sameFile[name] = sameFile.TryGetValue(name, out int n) ? n + 1 : 1;
            }
            var names = new Dictionary<string, string>();
            var taken = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
            foreach (string file in scripts)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (sameFile[name] > 1) name += "-" + Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(file)));
                names[file] = name;
                taken[name] = taken.TryGetValue(name, out int n) ? n + 1 : 1;
            }
            foreach (string file in scripts)
            {
                if (taken[names[file]] == 1) continue;
                uint hash = 2166136261;
                foreach (char c in Path.GetFullPath(file)) hash = unchecked((hash ^ c) * 16777619);
                names[file] = Path.GetFileNameWithoutExtension(file) + "-" + hash.ToString("x8");
            }
            return names;
        }

        IEnumerator Run()
        {
            Times = Distinct(Times);
            System.Array.Sort(Times);     // each is waited for in turn
            Yaws = Distinct(Yaws);
            _timeNames = Labels(Times, "0.#");
            _yawNames = Labels(Yaws, "0");
            var scripts = new List<string>();
            foreach (string file in ScriptFiles) if (!scripts.Contains(file)) scripts.Add(file);
            ScriptFiles = scripts.ToArray();
            Dictionary<string, string> names = Names(ScriptFiles);
            float longest = 0f;
            foreach (float t in Times) longest = Mathf.Max(longest, t);
            _deadline = Time.realtimeSinceStartup + (longest + PlaybackLimit + SettleLimit + 30f) * Mathf.Max(1, ScriptFiles.Length) + 60f;

            Directory.CreateDirectory(OutputDir);
            File.WriteAllText(Path.Combine(OutputDir, "manifest.ndjson"), "");
            File.WriteAllText(Path.Combine(OutputDir, "census.ndjson"), "");

            if (OfHost)
            {
                yield return ShootHost();
                Finish(0);
                yield break;
            }

            // let the app finish building itself
            yield return null;
            yield return null;
            ImagineApp app = ImagineApp.Instance;
            if (app == null)
            {
                Debug.LogError("Snapshot: no ImagineApp in the scene");
                Finish(1);
                yield break;
            }
            if (ImagineApp.DataFolder == null)
            {
                Debug.LogError("Snapshot: refusing to run on the player's own storage");
                Finish(1);
                yield break;
            }
            _dataRoot = Path.GetDirectoryName(ImagineApp.DataFolder);
            Debug.Log("Snapshot: storage " + ImagineApp.DataFolder + " in place of " + Profile.Personal);
            _atStart.AddRange(SceneManager.GetActiveScene().GetRootGameObjects());
            Bare(app);

            if (Sheet.Length > 0)
            {
                foreach (string sheet in Sheet.Split(';')) yield return ShootSheet(app, sheet);
                Finish(0);
                yield break;
            }
            if (ScriptFiles.Length == 0)
            {
                yield return Shoot(app, "welcome", null, "");
            }
            bool used = false;
            foreach (string file in ScriptFiles)
            {
                if (!File.Exists(file))
                {
                    // the others are still shot, for what they show; the run has failed all the same
                    Debug.LogError("Snapshot: missing script " + file);
                    _code = Mathf.Max(_code, 1);
                    continue;
                }
                if (used)
                {
                    yield return Fresh(app);
                    app = ImagineApp.Instance;
                    Bare(app);
                }
                used = true;
                yield return Shoot(app, names[file], File.ReadAllText(file), file);
            }
            if (_probe) yield return Probe(app);
            Finish(0);
        }

        void Bare(ImagineApp app)
        {
            if (!_bare) return;
            // pictures of the world alone: no terminal across the middle, no hands in the corners
            app.Terminal.gameObject.SetActive(false);
            app.Rig.ShowHand(true, false);
            app.Rig.ShowHand(false, false);
        }

        /// <summary>A new app in place of the used one: whatever the last script left queued, made or saved goes with it.</summary>
        IEnumerator Fresh(ImagineApp app)
        {
            app.Conductor.Abort();
            app.World.ResetEverything(0.1f);    // what outlives the app itself: made things, gravity
            yield return null;
            Destroy(app.gameObject);
            foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
                if (!_atStart.Contains(root)) Destroy(root);
            yield return null;
            yield return null;
            ImagineApp.DataFolder = Path.Combine(_dataRoot, "scene" + (++_scenes));
            new GameObject("ImagineVR").AddComponent<ImagineApp>();
            yield return null;
            yield return null;
        }

        /// <summary>What is still changing, or null when the world is as the script left it.</summary>
        static string Moving(ImagineApp app)
        {
            if (app.Conductor.Busy) return "the script to play";
            if (app.Saves.Loading) return "a saved place to load";
            if (app.World.Terrain.Busy) return "the ground";
            if (app.World.Sky.Changing) return "the sky";
            foreach (Group g in app.World.Objects.Groups)
                if (g.Dirty || Mathf.Abs(g.Appear - g.AppearTarget) > 0.001f) return "scenery to appear";
            return null;
        }

        /// <summary>
        /// Waits for the script to have played and the world to have stopped changing. Each has a
        /// limit; a run that reaches one still takes its pictures, and then fails.
        /// </summary>
        IEnumerator Settle(ImagineApp app, string name)
        {
            _settled = true;
            float playBy = Time.time + PlaybackLimit, settleBy = -1f, calmSince = Time.time;
            while (true)
            {
                string moving = Moving(app);
                if (moving != null) calmSince = Time.time;
                else if (Time.time - calmSince >= Calm) yield break;
                if (settleBy < 0f && !app.Conductor.Busy) settleBy = Time.time + SettleLimit;
                if (Time.time > (settleBy < 0f ? playBy : settleBy))
                {
                    Debug.LogError("Snapshot: " + name + " timed out waiting for " + (moving ?? "the world to stay still"));
                    _settled = false;
                    _code = Mathf.Max(_code, 2);
                    yield break;
                }
                yield return null;
            }
        }

        /// <summary>What is really in the renderers after a script, written beside its pictures.</summary>
        void Census(ImagineApp app, string name)
        {
            app.World.Objects.Census(out int renderers, out int items, out int triangles);
            app.World.Structures.Census(out int structureRenderers, out int structureTriangles);
            string line = "{\"scene\":" + MiniJson.Serialize(name) + ",\"groups\":" + app.World.Objects.Count + ",\"renderers\":" + renderers + ",\"items\":" + items +
                ",\"triangles\":" + triangles + ",\"alive\":" + Creature.All.Count + ",\"props\":" + app.World.Props.All.Count +
                ",\"rules\":" + app.World.Rules.Count + ",\"riding\":\"" + (app.World.Vehicle != null ? app.World.Vehicle.Asset : null) + "\",\"editor\":" + (Application.isEditor ? "true" : "false") +
                ",\"structure_zones\":" + app.World.Structures.ZoneCount + ",\"structure_doors\":" + app.World.Structures.DoorCount +
                ",\"structure_renderers\":" + structureRenderers + ",\"structure_triangles\":" + structureTriangles + "}";
            File.AppendAllText(Path.Combine(OutputDir, "census.ndjson"), line + "\n");
            Debug.Log("Snapshot: " + line);
            // which groups the triangles are in, heaviest first
            var groups = new List<Group>(app.World.Objects.Groups);
            groups.Sort((a, b) => b.Triangles.CompareTo(a.Triangles));
            for (int i = 0; i < Mathf.Min(12, groups.Count); i++)
                Debug.Log("Snapshot: heavy " + name + " " + groups[i].Id + " items " + groups[i].Drawn + " triangles " + groups[i].Triangles);
        }

        /// <summary>
        /// The experiment behind the way scenery is drawn. Two magenta cubes are put in front of the
        /// camera: the left one through GPU instancing with a material made at runtime (how scenery
        /// used to be drawn), the right one as an ordinary renderer (how it is drawn now). In the
        /// editor both appear. In a build, the left one is missing if instancing variants are stripped.
        /// </summary>
        IEnumerator Probe(ImagineApp app)
        {
            app.World.ResetEverything(0.1f);
            yield return new WaitForSeconds(0.5f);
            app.World.Apply(Statement.Make("sky", "preset", "white_room", "t", 0.2));
            yield return new WaitForSeconds(1f);
            app.Rig.DesktopLookAt(0f, 0f);
            Mesh cube = Library.Asset("cube").Mesh;
            var instanced = new Material(Shader.Find("ImagineVR/Lit")) { enableInstancing = true };
            var block = new MaterialPropertyBlock();
            block.SetColor("_Tint", Color.magenta);
            block.SetFloat("_Appear", 1f);
            var matrices = new[] { Matrix4x4.TRS(new Vector3(-1.2f, 1f, 4f), Quaternion.identity, Vector3.one) };
            var ordinary = new GameObject("ProbeOrdinary");
            ordinary.transform.position = new Vector3(1.2f, 1f, 4f);
            ordinary.AddComponent<MeshFilter>().sharedMesh = cube;
            MeshRenderer mr = ordinary.AddComponent<MeshRenderer>();
            mr.sharedMaterial = app.World.Objects.LitMaterial;
            mr.SetPropertyBlock(block);
            for (int i = 0; i < 4; i++)
            {
                Graphics.RenderMeshInstanced(new RenderParams(instanced) { matProps = block, worldBounds = new Bounds(Vector3.zero, Vector3.one * 100f) }, cube, 0, matrices, 1);
                yield return null;
            }
            Graphics.RenderMeshInstanced(new RenderParams(instanced) { matProps = block, worldBounds = new Bounds(Vector3.zero, Vector3.one * 100f) }, cube, 0, matrices, 1);
            string file = Path.Combine(OutputDir, "probe.png");
            Texture2D tex = Capture(app, file, true);
            bool Magenta(int x) { Color c = tex.GetPixel(x, Height / 2 - 20); return c.r > 0.5f && c.b > 0.5f && c.g < 0.45f; }
            bool left = false, right = false;
            for (int x = 0; x < Width / 2; x += 4) left |= Magenta(x);
            for (int x = Width / 2; x < Width; x += 4) right |= Magenta(x);
            string line = "{\"probe\":true,\"instanced_drew\":" + (left ? "true" : "false") + ",\"ordinary_drew\":" + (right ? "true" : "false") + ",\"editor\":" + (Application.isEditor ? "true" : "false") + "}";
            File.AppendAllText(Path.Combine(OutputDir, "census.ndjson"), line + "\n");
            Debug.Log("Snapshot: " + line);
            Note("probe", true, "file", "probe.png");
            Destroy(tex);
            Destroy(ordinary);
        }

        IEnumerator Shoot(ImagineApp app, string name, string script, string source)
        {
            Random.InitState(1);
            if (script != null) app.Conductor.SubmitScript(script, Path.GetFileNameWithoutExtension(source).Replace('-', ' '));
            float start = Time.time;
            foreach (float t in Times)
            {
                while (Time.time - start < t) yield return null;
                yield return Around(app, name, source, t);
            }
            yield return Settle(app, name);
            yield return Around(app, name, source, -1f);
            yield return See(app, name, source);
            Census(app, name);
            Note("script", source, "census", true, "settled", _settled);
        }

        /// <summary>
        /// What a fixture says is to be seen of it, in a file beside it: `name.see.json` for `name.ndjson`.
        ///   [{"id":"lighthouse"}, {"id":"trees","instance":1,"min":0.6,"area":0.001,"yaw":90,"pitch":0}]
        /// `id` is a thing or a group, `instance` which one of them, `min` the least part of it that must be seen
        /// and `area` the least part of the picture (both may be 0 for what is small or half hidden on purpose),
        /// `yaw` and `pitch` the way the player looks. Without the file nothing more is asked of a fixture.
        /// </summary>
        IEnumerator See(ImagineApp app, string name, string source)
        {
            string path = source.Length > 0 ? Path.ChangeExtension(source, ".see.json") : null;
            if (path == null || !File.Exists(path)) yield break;
            var asked = MiniJson.Parse(File.ReadAllText(path)) as List<object>;
            if (asked == null || asked.Count == 0) throw new System.FormatException("Snapshot: " + path + " is not a list of things to see");
            for (int i = 0; i < asked.Count; i++)
            {
                var one = (Dictionary<string, object>)asked[i];
                float Number(string key, float fallback) => one.TryGetValue(key, out object v) ? System.Convert.ToSingle(v, CultureInfo.InvariantCulture) : fallback;
                string id = (string)one["id"];
                float yaw = Number("yaw", Yaws[0]);
                app.Rig.DesktopLookAt(yaw, Number("pitch", Pitch));
                yield return null;
                yield return null;
                string view = name + "_see" + i + ".png", mask = name + "_see" + i + "_mask.png";
                Capture(app, Path.Combine(OutputDir, view));
                Visibility.Result r = Visibility.Measure(app.World, app.Rig.Cam, id, (int)Number("instance", -1), Width, Height,
                    Number("min", Visibility.MinCoverage), Number("area", Visibility.MinArea), Path.Combine(OutputDir, mask));
                bool seen = r.Verdict == Visibility.Verdict.Seen;
                Note("script", source, "see", (double)i, "id", id, "verdict", r.Verdict.ToString(), "coverage", (double)r.Coverage, "area", (double)r.Area, "file", view);
                string told = id + " in " + name + ": " + (seen ? "seen" : r.Verdict == Visibility.Verdict.Occluded ? "occluded" : r.Verdict == Visibility.Verdict.OffCamera ? "off camera" : "absent")
                    + ", " + r.Coverage.ToString("P0", CultureInfo.InvariantCulture) + " of it in view; " + Path.Combine(OutputDir, view);
                if (seen) Debug.Log("Snapshot: " + told);
                else
                {
                    Debug.LogError("Snapshot: failed to see " + told);
                    _code = Mathf.Max(_code, 1);
                }
            }
            app.Rig.DesktopLookAt(0f, Pitch);
        }

        /// <summary>A picture each way, at a time after the script began, or the `final` one when the time is negative.</summary>
        IEnumerator Around(ImagineApp app, string name, string source, float t)
        {
            foreach (float yaw in Yaws)
            {
                app.Rig.DesktopLookAt(yaw, Pitch);
                yield return null;   // (WaitForEndOfFrame never fires in batch mode)
                yield return null;
                app.Hud.Place();     // this is before the frame's LateUpdate: a fast ride has left the HUD a frame behind
                string when = t < 0f ? "final" : "t" + _timeNames[t];
                string file = name + "_" + when + "_y" + _yawNames[yaw] + ".png";
                if (!_written.Add(file))
                {
                    Debug.LogError("Snapshot: two pictures would both be " + file);
                    _code = Mathf.Max(_code, 1);
                    continue;
                }
                Capture(app, Path.Combine(OutputDir, file));
                Note("script", source, "time", t < 0f ? (object)"final" : (double)t, "yaw", (double)yaw, "file", file);
            }
            app.Rig.DesktopLookAt(0f, Pitch);   // face the terminal again so it does not wander off
        }

        /// <summary>
        /// Stands every asset of a category in rows on a plain floor, each scaled to the same
        /// size and labelled with its id, and takes one picture. A quick way to look over the library.
        /// </summary>
        IEnumerator ShootSheet(ImagineApp app, string spec)
        {
            string[] parts = spec.Split(':');
            string category = parts[0];
            int page = parts.Length > 1 ? int.Parse(parts[1]) : 0;
            const int perRow = 7, rows = 3, perPage = perRow * rows;
            var picked = new List<AssetDef>();
            foreach (AssetDef a in Library.AssetList) if (category == "all" || a.Category == category) picked.Add(a);

            app.Terminal.gameObject.SetActive(false);
            app.Rig.ShowHand(true, false);
            app.Rig.ShowHand(false, false);
            app.World.ResetToDark(0.2f);
            yield return new WaitForSeconds(0.6f);
            app.World.Apply(Statement.Make("sky", "preset", parts.Length > 2 ? parts[2] : "morning", "t", 0.2));
            app.World.Apply(Statement.Make("terrain", "type", "flat", "material", "concrete", "t", 0.2));
            yield return new WaitForSeconds(0.8f);
            for (int i = page * perPage; i < Mathf.Min(picked.Count, (page + 1) * perPage); i++)
            {
                AssetDef def = picked[i];
                int slot = i - page * perPage, row = slot / perRow, col = slot % perRow;
                Bounds b = def.Bounds;
                float biggest = Mathf.Max(b.size.x, b.size.y, b.size.z, 0.01f);
                float scale = 2.3f / biggest;
                float x = (col - (perRow - 1) * 0.5f) * 3.1f, z = 15f + row * 3f, y = row * 3.1f - b.min.y * scale;
                Statement s = Statement.Make("spawn", "id", "sheet" + i, "asset", def.Id, "scale", (double)scale, "t", 0.2,
                    "at", new List<object> { (double)x, (double)y, (double)z });
                Group g = app.World.Objects.Spawn(s);
                if (g != null) app.World.AddLabel(g, def.Id, new Vector3(x, row * 3.1f - 0.4f, z - 1.2f), 0f, 3.2f);
            }
            yield return new WaitForSeconds(1.6f);
            app.Rig.DesktopLookAt(0f, -6.5f);
            float fov = app.Rig.Cam.fieldOfView;
            app.Rig.Cam.fieldOfView = 38f;
            yield return null;
            yield return null;
            Capture(app, Path.Combine(OutputDir, "sheet_" + category + "_" + page + ".png"));
            Note("sheet", spec, "file", "sheet_" + category + "_" + page + ".png");
            app.Rig.Cam.fieldOfView = fov;
            app.Terminal.gameObject.SetActive(true);
            Debug.Log("Snapshot: sheet " + category + " page " + page + " shows " + Mathf.Max(0, Mathf.Min(picked.Count - page * perPage, perPage)) + " of " + picked.Count);
        }

        void Update()
        {
            if (!_finished && _deadline > 0f && Time.realtimeSinceStartup > _deadline)
            {
                Debug.LogError("Snapshot: timed out");
                Finish(2);
            }
        }

        void Capture(ImagineApp app, string file) { Destroy(Capture(app, file, true)); }

        Texture2D Capture(ImagineApp app, string file, bool keep)
        {
            Camera cam = app.Rig.Cam;
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            RenderTexture previous = cam.targetTexture;
            cam.targetTexture = rt;
            Texture2D tex = Drawn(cam, file);
            cam.targetTexture = previous;
            rt.Release();
            Destroy(rt);
            return tex;
        }

        /// <summary>What a camera that has a picture to draw to draws, and saves it.</summary>
        Texture2D Drawn(Camera cam, string file)
        {
            cam.Render();
            return SavedPicture(cam.targetTexture, file);
        }

        Texture2D SavedPicture(RenderTexture source, string file)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = source;
            var tex = new Texture2D(source.width, source.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            tex.Apply();
            RenderTexture.active = previous;
            File.WriteAllBytes(file, tex.EncodeToPNG());
            Debug.Log("Snapshot: wrote " + file);
            return tex;
        }

        public static float[] ParseList(string text, float[] fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            var values = new List<float>();
            foreach (string part in text.Split(','))
            {
                if (float.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) values.Add(v);
            }
            return values.Count > 0 ? values.ToArray() : fallback;
        }
    }
}
