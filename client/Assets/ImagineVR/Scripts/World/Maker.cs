using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `make`: a new asset built from parts, for whatever the library lacks. What comes out is an
    /// AssetDef like any baked one, so everything that works for a library asset (spawn, scatter,
    /// give, ride, behavior, physics, rules) works for a made one with no code of its own.
    ///
    /// Nothing here refuses anything. A part that is wrong in some way is built as the nearest
    /// sensible shape; a part that cannot be built at all is skipped and the rest still stand.
    /// (Its predecessor validated strictly and rejected whole things for one bad field.)
    /// </summary>
    public static class Maker
    {
        public const int MaxParts = 120;

        /// <summary>The name a `make` defines.</summary>
        public static string NameOf(Statement s) => s.Str("name") ?? s.Str("id") ?? "thing";

        public static AssetDef Make(Statement s)
        {
            string name = NameOf(s);
            string kind = s.Str("kind", "thing");
            var parts = new List<Dictionary<string, object>>();
            if (s.Fields.TryGetValue("parts", out object raw) && raw is List<object> list)
                foreach (object item in list) if (item is Dictionary<string, object> part && parts.Count < MaxParts) parts.Add(part);
            Dictionary<string, object> fires = s.Obj("fires");
            // in the third version a tank, a jet or a dragon may shoot and still be what it is
            bool tool = kind == "tool" || fires != null && (kind == "thing" || kind == "tool");
            s.TryVec3("grip", out Vector3 grip);

            var def = new AssetDef
            {
                Id = name, Desc = "Made: " + name.Replace('_', ' '), Made = true,
                Category = kind == "animal" ? "animals" : kind == "person" ? "people" : kind == "vehicle" || kind == "flyer" ? "vehicles" : "made",
                Recipe = mb =>
                {
                    mb.Shade(0.045f);
                    // a tool is drawn barrel-forward and held barrel-up: "up" is where the controller points
                    if (tool) mb.Push(Vector3.zero, new Vector3(-90f, 0f, 0f)).Push(-grip);
                    Build(mb, parts);
                    if (tool) mb.Pop().Pop();
                },
            };
            foreach (Dictionary<string, object> part in parts) if (part.TryGetValue("asset", out object used) && used is string asset) def.Uses.Add(asset);
            if (kind == "flyer") def.Flies();
            // the third version
            def.Drive = s.Str("drive", "");
            if (s.TryVec3("seat", out Vector3 seat)) def.SeatAt(seat);
            def.Health = s.Num("health", 0f);
            def.Climb = s.Flag("climb");
            Dictionary<string, object> strike = s.Obj("strike");
            if (strike != null) { Statement k = Statement.Wrap(strike); def.Strikes(k.Num("power", 1.2f), k.Num("loft", 0f)); }

            Bounds b = def.Bounds;   // builds the mesh
            if (def.Mesh.vertexCount == 0)
            {
                def.Recipe = mb => mb.Col(new Color(0.8f, 0.8f, 0.85f)).BoxOn(Vector3.zero, Vector3.one * 0.4f);
                def.Rebuild();
                b = def.Bounds;
            }
            def.Size = Mathf.Max(b.size.y, 0.01f);
            float volume = Mathf.Max(b.size.x * b.size.y * b.size.z, 0.0001f);
            def.Solid(Mathf.Clamp(volume * 60f, 0.2f, 300f), 0.2f);

            if (tool) def.AsTool();
            // a gun in the hand, or a tank's cannon, a jet's guns, a dragon's breath: shots leave from the muzzle (or the `gun` parts)
            {
                if (fires != null)
                {
                    Statement f = Statement.Wrap(fires);
                    Vector3 muzzle;
                    if (f.TryVec3("muzzle", out Vector3 given)) muzzle = new Vector3(given.x - grip.x, given.z - grip.z, -(given.y - grip.y));
                    else muzzle = Tip(def.Mesh);
                    def.Muzzle = muzzle;
                    def.HasMuzzle = true;
                    def.ShotSound = f.Str("sound", "zap");
                    def.FireEvery = Mathf.Clamp(f.Num("every", 0.25f), 0.05f, 5f);
                    def.Automatic = f.Flag("auto");
                    def.ShotSpeed = Mathf.Clamp(f.Num("speed", 22f), 2f, 80f);
                    def.ShotSize = Mathf.Clamp(f.Num("size", 1f), 0.2f, 6f);
                    def.Pellets = Mathf.Clamp(f.Int("pellets", 1), 1, 12);
                    def.Spread = Mathf.Clamp(f.Num("spread", def.Pellets > 1 ? 5f : 0f), 0f, 30f);
                    def.ShotLife = def.Automatic ? 2.5f : 5f;
                    def.Damage = Mathf.Clamp(f.Num("damage", 1f), 0f, 1000f);
                    def.Magazine = Mathf.Clamp(f.Int("ammo", 0), 0, 999);
                    def.ReloadSeconds = Mathf.Clamp(f.Num("reload", 1.5f), 0.2f, 10f);
                    def.Recoil = Mathf.Clamp01(f.Num("recoil", 0f));
                    def.Hitscan = f.Flag("hitscan");
                    def.Blast = Mathf.Clamp(f.Num("blast", 0f), 0f, 15f);
                    if (f.TryColor("color", out Color shot)) def.Shoots(shot);
                    // `shoots`: a kind of burst, or the name of anything at all (looked up when fired, so it may be made later)
                    string shoots = f.Str("shoots", "");
                    if (Rules.IsBurst(shoots)) def.ShotBurst = shoots;
                    else if (shoots != name) def.ShotAsset = shoots;
                    if (tool) def.Behavior = "blaster";
                }
            }
            Library.Register(def);
            SessionLog.Write("made", "name", name, "as", kind, "parts", parts.Count, "triangles", def.Mesh.triangles.Length / 3,
                "size", b.size, "fires", fires != null);
            return def;
        }

        /// <summary>The front of the barrel: the middle of whatever reaches furthest along the tool's length.</summary>
        static Vector3 Tip(Mesh mesh)
        {
            Vector3[] verts = mesh.vertices;
            float top = float.NegativeInfinity;
            foreach (Vector3 v in verts) top = Mathf.Max(top, v.y);
            Vector3 sum = Vector3.zero;
            int n = 0;
            foreach (Vector3 v in verts) if (v.y > top - 0.015f) { sum += v; n++; }
            return n > 0 ? sum / n : new Vector3(0f, top, 0f);
        }

        // ------------------------------------------------------------------ parts

        /// <summary>Builds a list of parts into a mesh: for `make`, and for library assets written as parts (Resources/LibraryV3.json).</summary>
        public static void BuildParts(MeshBuilder mb, List<Dictionary<string, object>> parts) => Build(mb, parts);

        static void Build(MeshBuilder mb, List<Dictionary<string, object>> parts)
        {
            var byId = new Dictionary<string, Dictionary<string, object>>();
            foreach (Dictionary<string, object> part in parts)
                if (part.TryGetValue("id", out object id) && id is string key && !byId.ContainsKey(key)) byId[key] = part;

            // `only`: 0 or 1 draws just that side of a mirrored part, -1 whatever sides it has
            void Piece(MeshBuilder to, Dictionary<string, object> part, int only)
            {
                // what it hangs from, outermost first; a loop or a missing parent just ends the chain
                var chain = new List<Dictionary<string, object>> { part };
                Dictionary<string, object> at = part;
                bool mirror = Statement.Wrap(part).Has("mirror");
                while (chain.Count < 8 && at.TryGetValue("parent", out object p) && p is string parent && byId.TryGetValue(parent, out Dictionary<string, object> up) && !chain.Contains(up))
                {
                    chain.Insert(0, up);
                    mirror |= Statement.Wrap(up).Has("mirror");
                    at = up;
                }
                for (int side = Mathf.Max(only, 0); side < (mirror && only != 0 ? 2 : 1); side++)
                {
                    int before = to.TriangleCount, depth = to.Depth;
                    try { One(to, chain, side == 1); }
                    catch (System.Exception e)
                    {
                        // one bad part must not cost the user the whole thing
                        to.PopTo(depth);
                        to.Emit(0f).Look(0f);
                        SessionLog.Write("made_part_skipped", "shape", Statement.Wrap(part).Str("shape"), "why", e.GetType().Name, "kept_triangles", before);
                    }
                }
            }

            TurretParts turrets = TurretParts.Sort(mb, parts, byId);
            foreach (Dictionary<string, object> part in parts) if (turrets == null || !turrets.Owns(part)) Piece(mb, part, -1);
            turrets?.Build(mb, Piece);
        }

        static void One(MeshBuilder mb, List<Dictionary<string, object>> chain, bool mirrored)
        {
            int pushed = 0;
            foreach (Dictionary<string, object> link in chain)
            {
                Statement l = Statement.Wrap(link);
                Vector3 position = l.Vec("position", l.Vec("at", Vector3.zero)), rotation = l.Vec("rotation", l.Vec("rot", Vector3.zero));
                if (mirrored) { position.x = -position.x; rotation = new Vector3(rotation.x, -rotation.y, -rotation.z); }
                mb.Push(position, rotation);
                pushed++;
            }
            Dictionary<string, object> part = chain[chain.Count - 1];
            Statement p = Statement.Wrap(part);
            string shape = p.Str("shape", "cube");
            // a shape that needs a drawing and has none is the nearest plain shape, at a plain shape's size
            if (shape == "lathe" && Pairs(part, "profile").Count < 2) shape = "cylinder";
            else if (shape == "slab" && Pairs(part, "outline").Count < 3) shape = "cube";
            else if (shape == "tube" && Points(part, "points").Count < 2) shape = "capsule";
            bool drawn = shape == "lathe" || shape == "slab" || shape == "tube";
            Vector3 s = Vector3.one * (drawn ? 1f : 0.3f);
            foreach (string key in new[] { "size", "scale" })
            {
                if (p.TryVec3(key, out Vector3 three)) s = three;
                else if (part.TryGetValue(key, out object one) && one is double d) s = Vector3.one * (float)d;
            }
            s = new Vector3(Mathf.Max(Mathf.Abs(s.x), 0.001f), Mathf.Max(Mathf.Abs(s.y), 0.001f), Mathf.Max(Mathf.Abs(s.z), 0.001f));

            mb.Emit(Finishes.Emission(p)).Look(Finishes.Of(p, Mathf.Max(s.x, Mathf.Max(s.y, s.z))));
            Color color = p.TryColor("color", out Color given) ? given : new Color(0.78f, 0.78f, 0.82f);
            if (p.TryColor("color_top", out Color top))
            {
                float y0 = -s.y * 0.5f, y1 = s.y * 0.5f;
                if (shape == "dome") { y0 = 0f; y1 = s.y; }
                else if (drawn) Span(part, shape, s.y, ref y0, ref y1);
                mb.Grad(color, top, y0, y1);
            }
            else mb.Col(color);

            int copies = Mathf.Clamp(p.Int("repeat", 1), 1, 16);
            Vector3 step = p.Vec("step", Vector3.zero), turn = p.Vec("rotation", p.Vec("rot", Vector3.zero));
            if (mirrored) { step.x = -step.x; turn = new Vector3(turn.x, -turn.y, -turn.z); }
            step = Quaternion.Inverse(Quaternion.Euler(turn)) * step;   // `step` is measured like `position`, not along the turned part
            bool centred = shape != "dome" && !drawn;
            Vector3 anchor = !centred ? Vector3.zero : p.Str("anchor") == "top" ? Vector3.down * s.y * 0.5f : p.Str("anchor") == "bottom" ? Vector3.up * s.y * 0.5f : Vector3.zero;
            string role = p.Str("role", "");
            Dictionary<string, object> anim = p.Obj("anim");
            // what never stops turning is drawn apart and is no part of the body
            bool body = true;
            bool moves = anim != null || role == "wheel" || role == "spinner" || role == "steer" || role == "flap" || role == "door";
            for (int k = 0; k < copies; k++)
            {
                mb.Push(step * k + anchor, Vector3.zero, mirrored ? new Vector3(-1f, 1f, 1f) : Vector3.one);
                if (moves)
                {
                    Vector3? pivot = null;
                    if (p.TryVec3("pivot", out Vector3 hinge)) { if (mirrored) hinge.x = -hinge.x; pivot = hinge + step * k; }
                    mb.BeginPart(role, pivot);
                    PartDef open = mb.OpenPart;
                    if (open != null && anim != null)
                    {
                        Statement a = Statement.Wrap(anim);
                        open.Spin = a.Vec("spin", Vector3.zero);
                        open.Swing = a.Vec("swing", Vector3.zero);
                        open.Every = Mathf.Max(a.Num("every", 2f), 0.05f);
                        open.Bob = a.Num("bob", 0f);
                        open.When = a.Str("when", "always");
                        if (mirrored) { open.Spin = new Vector3(open.Spin.x, -open.Spin.y, -open.Spin.z); open.Swing = new Vector3(open.Swing.x, -open.Swing.y, -open.Swing.z); }
                        body = !open.Restless;
                    }
                }
                else if (role == "lamp" || role == "seat" || role == "gun" || role == "thruster") mb.Mark(role, Vector3.zero);
                int first = mb.VertexCount, pieces = mb.Pieces.Count;
                Shape(mb, p, part, shape, s);
                if (!body) mb.Pieces.RemoveRange(pieces, mb.Pieces.Count - pieces);
                else if (mb.Pieces.Count == pieces && !Hollow(mb, p, part, shape, s)) mb.Piece(first);
                if (p.Flag("climb") || shape == "asset" && Library.Asset(p.Str("asset", ""))?.Climb == true) mb.Hold(first);
                if (moves) mb.EndPart();
                mb.Pop();
            }
            mb.Emit(0f).Look(0f);
            for (int i = 0; i < pushed; i++) mb.Pop();
        }

        static void Span(Dictionary<string, object> part, string shape, float scaleY, ref float y0, ref float y1)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            if (shape == "tube") foreach (Vector3 v in Points(part, "points")) { lo = Mathf.Min(lo, v.y); hi = Mathf.Max(hi, v.y); }
            else foreach (Vector2 v in Pairs(part, shape == "lathe" ? "profile" : "outline")) { lo = Mathf.Min(lo, v.y); hi = Mathf.Max(hi, v.y); }
            if (lo < hi) { y0 = lo * scaleY; y1 = hi * scaleY; }
        }

        /// <summary>A number that can be built with. A point with one that cannot is left out: it would take the whole mesh with it.</summary>
        static bool Real(object v, out float f)
        {
            f = v is double d ? (float)d : float.NaN;
            if (!float.IsFinite(f)) return false;
            f = Mathf.Clamp(f, -1e4f, 1e4f);
            return true;
        }

        static List<Vector3> Points(Dictionary<string, object> part, string key)
        {
            var result = new List<Vector3>();
            if (part.TryGetValue(key, out object v) && v is List<object> list)
                foreach (object item in list)
                    if (item is List<object> p && p.Count == 3 && Real(p[0], out float x) && Real(p[1], out float y) && Real(p[2], out float z)) result.Add(new Vector3(x, y, z));
            return result;
        }

        static List<Vector2> Pairs(Dictionary<string, object> part, string key)
        {
            var result = new List<Vector2>();
            if (part.TryGetValue(key, out object v) && v is List<object> list)
                foreach (object item in list)
                    if (item is List<object> p && p.Count == 2 && Real(p[0], out float x) && Real(p[1], out float y)) result.Add(new Vector2(x, y));
            return result;
        }

        static void Taper(Dictionary<string, object> part, out float x, out float z)
        {
            x = z = 1f;
            if (!part.TryGetValue("taper", out object t)) return;
            if (Real(t, out float n)) x = z = n;
            else if (t is List<object> l && l.Count == 2 && Real(l[0], out float a) && Real(l[1], out float b)) { x = a; z = b; }
            x = Mathf.Clamp(x, 0f, 3f);
            z = Mathf.Clamp(z, 0f, 3f);
        }

        /// <summary>A shape with a way through it is several pieces. False for one that has none: it is one.</summary>
        static bool Hollow(MeshBuilder mb, Statement p, Dictionary<string, object> part, string shape, Vector3 s)
        {
            const int round = 12;
            // a ring lying flat, between two distances from its middle (of a circle one across, stretched to size)
            void Ring(float inner, float outer, float y0, float y1)
            {
                for (int i = 0; i < round; i++)
                {
                    float a0 = Mathf.PI * 2f * i / round, a1 = Mathf.PI * 2f * (i + 1) / round;
                    var b = new Bounds(new Vector3(Mathf.Cos(a0) * inner, y0, Mathf.Sin(a0) * inner), Vector3.zero);
                    b.Encapsulate(new Vector3(Mathf.Cos(a1) * inner, y1, Mathf.Sin(a1) * inner));
                    b.Encapsulate(new Vector3(Mathf.Cos(a0) * outer, y0, Mathf.Sin(a0) * outer));
                    b.Encapsulate(new Vector3(Mathf.Cos(a1) * outer, y0, Mathf.Sin(a1) * outer));
                    mb.Piece(new Bounds(Vector3.Scale(b.center, s), Vector3.Scale(b.size, s)));
                }
            }
            switch (shape)
            {
                case "torus":
                {
                    float tube = Mathf.Clamp(p.Num("radius", 0.15f), 0.02f, 0.45f);
                    float half = tube * Mathf.Sin(Mathf.PI / 3f);      // it is drawn six-sided, with a flat above and below
                    Ring(0.5f - tube * 2f, 0.5f, -half, half);
                    return true;
                }
                case "lathe":
                {
                    // a pipe, a well, a kerb round a pond: turned from an outline that keeps clear of the middle
                    float inner = float.MaxValue, outer = 0f, y0 = float.MaxValue, y1 = float.MinValue;
                    foreach (Vector2 v in Pairs(part, "profile")) { inner = Mathf.Min(inner, v.x); outer = Mathf.Max(outer, v.x); y0 = Mathf.Min(y0, v.y); y1 = Mathf.Max(y1, v.y); }
                    if (inner < outer * 0.4f) return false;
                    Ring(inner, outer, y0, y1);
                    return true;
                }
                case "tube":
                {
                    List<Vector3> points = Points(part, "points");
                    float r = Mathf.Max(p.Num("radius", 0.05f), 0.002f);
                    for (int i = 0; i + 1 < points.Count; i++)
                    {
                        Vector3 way = points[i + 1] - points[i];
                        mb.Push(Vector3.zero, Vector3.zero, s).Push((points[i] + points[i + 1]) * 0.5f, way.sqrMagnitude > 1e-9f ? Quaternion.FromToRotation(Vector3.up, way).eulerAngles : Vector3.zero);
                        mb.Piece(new Bounds(Vector3.zero, new Vector3(r * 2f, way.magnitude + r * 2f, r * 2f)));
                        mb.Pop().Pop();
                    }
                    return true;
                }
                case "slab":
                {
                    // an outline that turns inward (a gateway cut in a wall) is taken in upright strips
                    List<Vector2> o = Pairs(part, "outline");
                    bool left = false, right = false;
                    for (int i = 0; i < o.Count; i++)
                    {
                        Vector2 a = o[(i + 1) % o.Count] - o[i], b = o[(i + 2) % o.Count] - o[(i + 1) % o.Count];
                        float turn = a.x * b.y - a.y * b.x;
                        left |= turn > 1e-6f;
                        right |= turn < -1e-6f;
                    }
                    if (!left || !right) return false;
                    float thick = Mathf.Max(p.Num("thickness", 0.05f), 0.002f), lo = float.MaxValue, hi = float.MinValue;
                    var cuts = new List<float>();
                    foreach (Vector2 v in o) { cuts.Add(v.x); lo = Mathf.Min(lo, v.x); hi = Mathf.Max(hi, v.x); }
                    for (int i = 1; i < round; i++) cuts.Add(Mathf.Lerp(lo, hi, i / (float)round));
                    cuts.Sort();
                    var edges = new List<Vector2>();        // the lowest and highest each edge comes to in a strip
                    for (int c = 0; c + 1 < cuts.Count; c++)
                    {
                        float x0 = cuts[c], x1 = cuts[c + 1], mid = (x0 + x1) * 0.5f;
                        if (x1 - x0 < (hi - lo) * 0.001f) continue;
                        edges.Clear();
                        for (int i = 0; i < o.Count; i++)
                        {
                            Vector2 a = o[i], b = o[(i + 1) % o.Count];
                            if ((a.x > mid) == (b.x > mid)) continue;
                            float ya = Mathf.Lerp(a.y, b.y, (x0 - a.x) / (b.x - a.x)), yb = Mathf.Lerp(a.y, b.y, (x1 - a.x) / (b.x - a.x));
                            edges.Add(new Vector2(Mathf.Min(ya, yb), Mathf.Max(ya, yb)));
                        }
                        edges.Sort((a, b) => (a.x + a.y).CompareTo(b.x + b.y));
                        for (int i = 0; i + 1 < edges.Count; i += 2)
                        {
                            var b = new Bounds();
                            b.SetMinMax(new Vector3(-thick * 0.5f, edges[i].x, x0), new Vector3(thick * 0.5f, edges[i + 1].y, x1));     // drawn across Z (MeshBuilder.Slab)
                            mb.Piece(new Bounds(Vector3.Scale(b.center, s), Vector3.Scale(b.size, s)));
                        }
                    }
                    return true;
                }
            }
            return false;
        }

        static void Shape(MeshBuilder mb, Statement p, Dictionary<string, object> part, string shape, Vector3 s)
        {
            int sides = Mathf.Clamp(p.Int("sides", 12), 3, 24);
            Taper(part, out float tx, out float tz);
            float least = Mathf.Min(s.x, Mathf.Min(s.y, s.z));
            switch (shape)
            {
                case "sphere": mb.Sphere(Vector3.zero, s * 0.5f, Mathf.Max(s.x, Mathf.Max(s.y, s.z)) > 0.5f ? 2 : 1); break;
                case "blob": mb.Blob(Vector3.zero, s * 0.5f, Mathf.Clamp(p.Num("rough", 0.25f), 0f, 0.6f), p.Int("seed", 1), 1); break;
                case "cylinder": mb.Push(Vector3.zero, Vector3.zero, new Vector3(s.x, 1f, s.z)).Cyl(Vector3.down * s.y * 0.5f, 0.5f, 0.5f * tx, s.y, sides).Pop(); break;
                case "cone": mb.Push(Vector3.zero, Vector3.zero, new Vector3(s.x, 1f, s.z)).Cone(Vector3.down * s.y * 0.5f, 0.5f, s.y, sides).Pop(); break;
                case "capsule":
                    float height = Mathf.Max(s.y, s.x);
                    mb.Push(Vector3.zero, Vector3.zero, new Vector3(1f, 1f, s.z / s.x)).Capsule(Vector3.down * height * 0.5f, s.x * 0.5f, height, Mathf.Max(sides, 8)).Pop(); break;
                case "pyramid": mb.Push(Vector3.zero, Vector3.zero, s).Pyramid(Vector3.down * 0.5f, 1f, 1f).Pop(); break;
                case "torus":
                    float tube = Mathf.Clamp(p.Num("radius", 0.15f), 0.02f, 0.45f);
                    mb.Push(Vector3.zero, Vector3.zero, s).Torus(Vector3.zero, 0.5f - tube, tube, Mathf.Max(sides, 12), 6).Pop(); break;
                case "disc": mb.Push(Vector3.zero, Vector3.zero, new Vector3(s.x, 1f, s.z)).Cyl(Vector3.down * s.y * 0.5f, 0.5f, 0.5f, s.y, Mathf.Max(sides, 16)).Pop(); break;
                case "wedge": mb.Push(Vector3.zero, Vector3.zero, s).Wedge(Vector3.down * 0.5f, Vector3.one).Pop(); break;
                case "dome": mb.Push(Vector3.zero, Vector3.zero, new Vector3(s.x, 1f, s.z)).Dome(Vector3.zero, 0.5f, s.y, sides).Pop(); break;
                case "lathe":
                    List<Vector2> profile = Pairs(part, "profile");
                    if (profile.Count >= 2) mb.Push(Vector3.zero, Vector3.zero, s).Lathe(Vector3.zero, profile, sides).Pop();
                    else mb.Push(Vector3.zero, Vector3.zero, new Vector3(s.x, 1f, s.z)).Cyl(Vector3.zero, 0.5f, 0.5f, s.y, sides).Pop();
                    break;
                case "slab":
                    List<Vector2> outline = Pairs(part, "outline");
                    if (outline.Count >= 3) mb.Push(Vector3.zero, Vector3.zero, s).Slab(outline, Mathf.Max(p.Num("thickness", 0.05f), 0.002f)).Pop();
                    else mb.BevelBox(Vector3.zero, s, Mathf.Min(0.1f * least, 0.03f));
                    break;
                case "building": Architecture.Facade(mb, s, p); break;
                case "stairs":
                {
                    int steps = Mathf.Clamp(p.Int("steps", 6), 2, 40);
                    for (int i = 0; i < steps; i++)
                    {
                        float h = s.y * (i + 1) / steps, d = s.z / steps;
                        mb.BevelBox(new Vector3(0f, -s.y * 0.5f + h * 0.5f, -s.z * 0.5f + d * (i + 0.5f)), new Vector3(s.x, h, d), Mathf.Min(0.01f, d * 0.1f));
                    }
                    break;
                }
                case "arch":
                {
                    // two piers and a half ring over them: a doorway, a bridge, a gate
                    float pier = s.x * 0.18f;
                    int from = mb.VertexCount;
                    mb.BevelBox(new Vector3(-s.x * 0.5f + pier * 0.5f, -s.y * 0.15f, 0f), new Vector3(pier, s.y * 0.7f, s.z), 0.01f).Piece(from);
                    from = mb.VertexCount;
                    mb.BevelBox(new Vector3(s.x * 0.5f - pier * 0.5f, -s.y * 0.15f, 0f), new Vector3(pier, s.y * 0.7f, s.z), 0.01f).Piece(from);
                    float inner = s.x * 0.5f - pier, outer = s.x * 0.5f;
                    const int seg = 10;
                    for (int i = 0; i < seg; i++)
                    {
                        from = mb.VertexCount;
                        float a0 = Mathf.PI * i / seg, a1 = Mathf.PI * (i + 1) / seg;
                        Vector3 c = new Vector3(0f, s.y * 0.2f, 0f);
                        Vector3 i0 = c + new Vector3(Mathf.Cos(a0) * inner, Mathf.Sin(a0) * inner * 0.6f, 0f), i1 = c + new Vector3(Mathf.Cos(a1) * inner, Mathf.Sin(a1) * inner * 0.6f, 0f);
                        Vector3 o0 = c + new Vector3(Mathf.Cos(a0) * outer, Mathf.Sin(a0) * outer * 0.6f + pier * 0.6f, 0f), o1 = c + new Vector3(Mathf.Cos(a1) * outer, Mathf.Sin(a1) * outer * 0.6f + pier * 0.6f, 0f);
                        Vector3 f = Vector3.forward * s.z * 0.5f;
                        mb.Quad(i0 + f, o0 + f, o1 + f, i1 + f, Vector3.forward).Quad(i0 - f, o0 - f, o1 - f, i1 - f, Vector3.back);
                        mb.Quad(o0 - f, o1 - f, o1 + f, o0 + f, (o0 + o1) * 0.5f - c).Quad(i0 - f, i1 - f, i1 + f, i0 + f, c - (i0 + i1) * 0.5f);
                        mb.Piece(from);
                    }
                    break;
                }
                case "asset":
                {
                    // another asset as a part: a cannon on a ship, a rider on a horse, a lamp on a desk
                    AssetDef inner = Library.Asset(p.Str("asset", ""));
                    if (inner == null || inner.Made && inner.Id == p.Str("asset")) { mb.BevelBox(Vector3.zero, s, 0.02f); break; }
                    Bounds ib = inner.Bounds;
                    float k = Mathf.Min(s.x / Mathf.Max(ib.size.x, 0.01f), Mathf.Min(s.y / Mathf.Max(ib.size.y, 0.01f), s.z / Mathf.Max(ib.size.z, 0.01f)));
                    if (!p.Has("scale") && !p.Has("size")) k = 1f;
                    mb.Push(new Vector3(0f, -ib.size.y * k * 0.5f, 0f), Vector3.zero, Vector3.one * k);
                    inner.Recipe(mb);
                    mb.Pop();
                    break;
                }
                case "tube":
                    List<Vector3> points = Points(part, "points");
                    if (points.Count >= 2) mb.Push(Vector3.zero, Vector3.zero, s).Tube(points, Mathf.Max(p.Num("radius", 0.05f), 0.002f), Mathf.Clamp(p.Int("sides", 6), 3, 12)).Pop();
                    else mb.Capsule(Vector3.down * s.y * 0.5f, Mathf.Min(s.x, s.y) * 0.5f, s.y, 8);
                    break;
                default:
                    // a cube, and anything not recognised: edges worn a little, since a box with knife edges reads as a placeholder
                    mb.BevelBox(Vector3.zero, s, p.Has("bevel") ? Mathf.Clamp01(p.Num("bevel")) * 0.5f * least : Mathf.Min(0.1f * least, 0.03f), tx, tz);
                    break;
            }
        }
    }
}
