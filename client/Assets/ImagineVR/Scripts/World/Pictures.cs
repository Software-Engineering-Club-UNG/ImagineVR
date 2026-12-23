using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace ImagineVR
{
    /// <summary>
    /// Generated pictures (gen-v1): the panorama behind everything (`sky` with `image_url`) and the
    /// picture on the face of a plain shape (`spawn` or `scatter` with `image_url`).
    ///
    /// Only the key at the end of an `image_url` is used; the request always goes to the server in
    /// the settings, so no statement can send the app token anywhere else. A picture that does not
    /// come leaves the procedural sky or the plain shape that was already there.
    /// </summary>
    public sealed class Pictures : MonoBehaviour
    {
        /// <summary>Most pictures on shapes held at once; the oldest goes first. The sky is one more.</summary>
        public const int MaxPictures = 11;
        /// <summary>Most copies of one scatter that are given the picture.</summary>
        public const int MaxCopies = 24;
        public const int MaxBytes = 8 * 1024 * 1024, MaxSide = 4096;
        const float GiveUpAfter = 150f, RequestSeconds = 40f, Aspect = 4f / 3f;
        const string Route = "/v1/gen/";

        /// <summary>Where pictures are fetched from. Null (tests, snapshots): they stay as placeholders.</summary>
        public static ImagineSettings Server;

        /// <summary>Both shaders are in the build and run here: what `gen-v1` promises.</summary>
        public static bool Supported
        {
            get
            {
                if (_supported == null) _supported = Usable("ImagineVR/Picture") && Usable("ImagineVR/SkyPano");
                return _supported.Value;
            }
        }
        static bool? _supported;
        static bool Usable(string name) { Shader s = Shader.Find(name); return s != null && s.isSupported; }

        /// <summary>One picture: its download, its texture and, for those on shapes, its material.</summary>
        public sealed class Entry
        {
            public string Key;
            public Texture2D Texture;
            public Material Material;        // null for the sky, which uses the sky's own
            public bool Dead;
            internal float Since;
            internal int Users;
            internal float Fade;
            internal UnityWebRequest Request;
            internal readonly List<GameObject> Shown = new List<GameObject>();
        }

        readonly List<Entry> _entries = new List<Entry>();   // those on shapes, oldest first
        Entry _sky;
        Material _skyMaterial;
        Shader _plainSky;
        static Mesh _quad;

        public Entry Sky => _sky;
        public IReadOnlyList<Entry> OnShapes => _entries;

        /// <summary>The key in an `image_url`, or null when it is not the address of a generated picture.</summary>
        public static string KeyOf(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            int at = url.LastIndexOf(Route, System.StringComparison.Ordinal);
            if (at < 0) return null;
            string key = url.Substring(at + Route.Length);
            if (key.Length == 0 || key.Length > 40) return null;
            foreach (char c in key) if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9')) return null;
            return key;
        }

        // ------------------------------------------------------------------ the sky

        static readonly string[] Looks = { "preset", "top", "horizon", "bottom", "sun_color", "sun_elevation", "stars", "clouds", "cloud_color", "moon", "aurora", "nebula" };
        static readonly int PanoId = Shader.PropertyToID("_Pano"), PanoFadeId = Shader.PropertyToID("_PanoFade");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex"), FadeId = Shader.PropertyToID("_Fade");

        /// <summary>A `sky` statement was applied to `material`.</summary>
        public void ApplySky(Statement s, Material material)
        {
            string key = Supported ? KeyOf(s.Str("image_url")) : null;
            if (key == null)
            {
                // a sky that says how it looks replaces the painted one; `fog` or `cycle` alone leave it
                foreach (string look in Looks) if (s.Has(look)) { DropSky(); return; }
                return;
            }
            if (_sky != null && _sky.Key == key) return;
            DropSky();
            _skyMaterial = material;
            _sky = new Entry { Key = key };
            Fetch(_sky);
        }

        public void DropSky()
        {
            if (_sky == null) return;
            if (_plainSky != null && _skyMaterial != null)
            {
                _skyMaterial.SetTexture(PanoId, null);
                _skyMaterial.shader = _plainSky;
            }
            _plainSky = null;
            Dispose(_sky);
            _sky = null;
        }

        // ------------------------------------------------------------------ shapes

        /// <summary>A `spawn` or `scatter` was applied; `group` is null when it made loose physics things.</summary>
        public void Hang(World world, Statement s, Group group)
        {
            if (!Application.isPlaying || !Supported) return;
            string key = KeyOf(s.Str("image_url"));
            if (key == null) return;
            AssetDef def = Library.FindAsset(s.Str("asset", "cube")) ?? Library.Asset("cube");
            if (!def.Primitive) return;   // a picture goes on a face, and only a plain shape is known to have one
            Entry entry = null;
            if (group != null)
            {
                int copies = 0;
                foreach (GameObject extra in group.Extras)
                {
                    if (extra == null || copies >= MaxCopies || !(extra.TryGetComponent(out Creature _) || extra.TryGetComponent(out Mover _))) continue;
                    Transform visual = extra.transform.Find("Visual");
                    OnBody(entry ?? (entry = Get(key)), visual != null ? visual : extra.transform, def, s.Frame().position);
                    copies++;
                }
                if (group.Items.Count > 0)
                {
                    var host = new GameObject("Picture_" + group.Id);
                    host.transform.SetParent(world.transform, false);
                    host.AddComponent<PictureHang>().Init(this, entry ?? (entry = Get(key)), world, group, def, s.Frame().position);
                }
            }
            else
            {
                string id = s.Str("id");
                int copies = 0;
                foreach (Prop prop in world.Props.All)
                {
                    if (prop == null || id == null || prop.GroupId != id || copies >= MaxCopies) continue;
                    OnBody(entry ?? (entry = Get(key)), prop.transform, def, s.Frame().position);
                    copies++;
                }
            }
        }

        void OnBody(Entry entry, Transform body, AssetDef def, Vector3 viewer)
        {
            GameObject go = Quad(entry);
            go.transform.SetParent(body, false);
            Vector3 scale = body.lossyScale;
            Face(def.Bounds, scale, body.InverseTransformPoint(viewer), out Vector3 point, out Quaternion turn, out Vector2 size, out int u, out int v);
            go.transform.localPosition = point;
            go.transform.localRotation = turn;
            go.transform.localScale = new Vector3(size.x / Mathf.Max(0.001f, Mathf.Abs(scale[u])), size.y / Mathf.Max(0.001f, Mathf.Abs(scale[v])), 1f);
            go.AddComponent<PictureHang>().Init(this, entry);
        }

        /// <summary>
        /// Which face of a box of these bounds, stretched by `scale`, takes the picture: the largest,
        /// the front one when they are alike; of two opposite ones the one towards `viewer`, and the
        /// top of anything flat. `point` is in the shape's own units, `size` in metres, `u` and `v`
        /// the axes the picture's width and height lie along.
        /// </summary>
        public static void Face(Bounds b, Vector3 scale, Vector3 viewer, out Vector3 point, out Quaternion turn, out Vector2 size, out int u, out int v)
        {
            Vector3 m = Vector3.Scale(b.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            float front = m.x * m.y, top = m.x * m.z, side = m.z * m.y;
            int n = top > front * 1.05f && top >= side ? 1 : side > front * 1.05f ? 0 : 2;
            u = n == 0 ? 2 : 0;
            v = n == 1 ? 2 : 1;
            float sign = n == 1 || viewer[n] >= b.center[n] ? 1f : -1f;
            Vector3 normal = Vector3.zero;
            normal[n] = sign;
            point = b.center;
            point[n] += sign * (b.extents[n] + 0.006f / Mathf.Max(0.001f, Mathf.Abs(scale[n])));
            turn = Quaternion.LookRotation(-normal, n == 1 ? Vector3.forward : Vector3.up);
            float width = Mathf.Min(m[u] * 0.94f, m[v] * 0.94f * Aspect);
            size = new Vector2(width, width / Aspect);
        }

        internal GameObject Quad(Entry entry)
        {
            if (_quad == null)
            {
                _quad = new Mesh { name = "PictureQuad" };
                _quad.vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(-0.5f, 0.5f), new Vector3(0.5f, 0.5f), new Vector3(0.5f, -0.5f) };
                _quad.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
                _quad.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
                _quad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            }
            var go = new GameObject("Picture");
            go.AddComponent<MeshFilter>().sharedMesh = _quad;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sharedMaterial = entry.Material;
            entry.Shown.Add(go);
            return go;
        }

        // ------------------------------------------------------------------ keeping

        Entry Get(string key)
        {
            foreach (Entry e in _entries) if (e.Key == key) return e;
            while (_entries.Count >= MaxPictures) Evict(_entries[0]);
            var entry = new Entry { Key = key, Material = new Material(Shader.Find("ImagineVR/Picture")) { name = "Picture_" + key } };
            _entries.Add(entry);
            Fetch(entry);
            return entry;
        }

        internal void Use(Entry entry) { entry.Users++; }

        /// <summary>One thing showing this picture is gone. The last one takes the picture with it.</summary>
        internal void Release(Entry entry)
        {
            if (entry.Dead || --entry.Users > 0) return;
            _entries.Remove(entry);
            Dispose(entry);
        }

        /// <summary>Takes the picture off everything that shows it: the plain shapes are left.</summary>
        void Evict(Entry entry)
        {
            _entries.Remove(entry);
            foreach (GameObject go in entry.Shown) if (go != null) Destroy(go);
            Dispose(entry);
        }

        static void Dispose(Entry entry)
        {
            entry.Dead = true;
            entry.Request?.Abort();
            if (entry.Texture != null) Free(entry.Texture);
            if (entry.Material != null) Free(entry.Material);
            entry.Texture = null;
            entry.Material = null;
        }

        static void Free(Object o) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }

        // ------------------------------------------------------------------ fetching

        /// <summary>
        /// The user has stopped what was being made: the pictures asked for since then that are not here yet
        /// are not waited for, and what they were for stays as it is seen. Returns their keys.
        /// </summary>
        public List<string> Abandon(float since)
        {
            var keys = new List<string>();
            if (_sky != null && _sky.Texture == null && _sky.Since >= since) { keys.Add(_sky.Key); DropSky(); }
            for (int i = _entries.Count - 1; i >= 0; i--)
                if (_entries[i].Texture == null && _entries[i].Since >= since) { keys.Add(_entries[i].Key); Evict(_entries[i]); }
            return keys;
        }

        void Fetch(Entry entry)
        {
            entry.Since = Time.time;
            if (Server != null && Application.isPlaying) StartCoroutine(Download(entry, Server.ServerUrl.TrimEnd('/') + Route + entry.Key, Server.AppToken));
        }

        IEnumerator Download(Entry entry, string url, string token)
        {
            float deadline = Time.realtimeSinceStartup + GiveUpAfter;
            int faults = 0;
            while (!entry.Dead && Time.realtimeSinceStartup < deadline)
            {
                float wait;
                using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(url, true))
                {
                    request.timeout = (int)RequestSeconds;
                    request.redirectLimit = 0;   // the token goes to our server and nowhere it points
                    request.SetRequestHeader("X-App-Token", token);
                    entry.Request = request;
                    UnityWebRequestAsyncOperation op = request.SendWebRequest();
                    bool tooBig = false;
                    while (!op.isDone)
                    {
                        if (!tooBig && request.downloadedBytes > MaxBytes) { tooBig = true; request.Abort(); }
                        yield return null;
                    }
                    entry.Request = null;
                    if (entry.Dead) yield break;
                    if (tooBig) break;
                    if (request.responseCode == 202)
                    {
                        // still being made: ask again, no sooner than the server says
                        float.TryParse(request.GetResponseHeader("Retry-After"), out float after);
                        wait = Mathf.Clamp(after, 2f, 10f);
                    }
                    else if (request.result == UnityWebRequest.Result.Success && request.downloadedBytes <= MaxBytes)
                    {
                        Texture2D texture = DownloadHandlerTexture.GetContent(request);
                        if (texture != null && texture.width <= MaxSide && texture.height <= MaxSide) { Arrive(entry, texture); yield break; }
                        if (texture != null) Free(texture);
                        break;
                    }
                    else if (request.result == UnityWebRequest.Result.ConnectionError && ++faults < 3) wait = 3f;
                    else break;
                }
                yield return new WaitForSecondsRealtime(wait);
            }
            if (!entry.Dead) Fail(entry);
        }

        /// <summary>The picture is here. It takes ownership of the texture.</summary>
        public void Arrive(Entry entry, Texture2D texture)
        {
            if (entry.Dead) { Free(texture); return; }
            if (entry.Texture != null) Free(entry.Texture);
            entry.Texture = texture;
            entry.Fade = 0f;
            texture.wrapModeU = entry == _sky ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            texture.wrapModeV = TextureWrapMode.Clamp;
            if (entry != _sky) { entry.Material.SetTexture(MainTexId, texture); return; }
            Shader pano = Shader.Find("ImagineVR/SkyPano");
            if (_skyMaterial == null || pano == null) return;
            if (_plainSky == null) _plainSky = _skyMaterial.shader;
            _skyMaterial.shader = pano;
            _skyMaterial.SetTexture(PanoId, texture);
            _skyMaterial.SetFloat(PanoFadeId, 0f);
        }

        public void Fail(Entry entry)
        {
            SessionLog.Write("picture", "key", entry.Key, "problem", "did not arrive");
            if (entry == _sky) DropSky();
            else if (!entry.Dead) Evict(entry);
        }

        void Update()
        {
            float step = Time.deltaTime;
            foreach (Entry e in _entries)
                if (e.Texture != null && e.Fade < 1f) e.Material.SetFloat(FadeId, e.Fade = Mathf.Min(1f, e.Fade + step / 0.6f));
            if (_sky != null && _sky.Texture != null && _sky.Fade < 1f && _skyMaterial != null)
                _skyMaterial.SetFloat(PanoFadeId, _sky.Fade = Mathf.Min(1f, _sky.Fade + step / 2f));
        }

        void OnDestroy()
        {
            DropSky();
            foreach (Entry e in _entries) Dispose(e);
            _entries.Clear();
        }
    }

    /// <summary>
    /// Holds a picture for as long as something shows it. On a body it just rides along; for still
    /// scenery, which is combined into shared meshes, it keeps a quad in front of each copy.
    /// </summary>
    public sealed class PictureHang : MonoBehaviour
    {
        Pictures _owner;
        Pictures.Entry _entry;
        World _world;
        Group _group;
        AssetDef _def;
        Vector3 _viewer;
        readonly List<GameObject> _quads = new List<GameObject>();

        internal void Init(Pictures owner, Pictures.Entry entry, World world = null, Group group = null, AssetDef def = null, Vector3 viewer = default)
        {
            _owner = owner;
            _entry = entry;
            _world = world;
            _group = group;
            _def = def;
            _viewer = viewer;
            owner.Use(entry);
            if (group != null) LateUpdate();
        }

        // the ground may move under them, and `modify` may rescale them, add to them or take one away
        // Not one of the group's `Extras`: a group with none is one that is counted as plain scenery.
        void LateUpdate()
        {
            if (_group == null) return;
            if (_group.Removing || _entry.Dead) { _group = null; Destroy(gameObject); return; }
            int count = Mathf.Min(_group.Items.Count, Pictures.MaxCopies);
            while (_quads.Count < count)
            {
                GameObject made = _owner.Quad(_entry);
                made.transform.SetParent(transform, false);
                _quads.Add(made);
            }
            for (int i = 0; i < _quads.Count; i++)
            {
                GameObject quad = _quads[i];
                if (quad == null) continue;
                // shown once the shape has popped in; a shape that turns or floats is moved by its shader, which this cannot follow
                bool show = i < count && _group.Appear > 0.9f && _group.Motion == Vector4.zero;
                if (quad.activeSelf != show) quad.SetActive(show);
                if (!show) continue;
                Placement p = _group.Items[i];
                Vector3 at = p.Position, scale = p.Scale * _group.Scale;
                if (p.Grounded) at.y += _world.SurfaceHeight(at.x, at.z);
                Quaternion back = Quaternion.Inverse(p.Rotation);
                Pictures.Face(_def.Bounds, scale, back * (_viewer - at), out Vector3 point, out Quaternion turn, out Vector2 size, out _, out _);
                quad.transform.SetPositionAndRotation(at + p.Rotation * Vector3.Scale(scale, point), p.Rotation * turn);
                quad.transform.localScale = new Vector3(size.x, size.y, 1f);
            }
        }

        void OnDestroy()
        {
            if (_owner != null && _entry != null) _owner.Release(_entry);
        }
    }
}
