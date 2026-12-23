using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `health` on a thing: blows take it away, and at nothing it raises `die`. Without it, a
    /// creature still goes down at one hit and gets up again, as it always did; with it, hits
    /// before the last only make it flinch, and the last keeps it down.
    /// </summary>
    public sealed class Health : MonoBehaviour
    {
        public float Hp = 1f, Max = 1f;
        public string Team = "";
        public bool Dead;
        public string Breaks;       // shatters into pieces at nothing: glass, wood, stone, metal, crate
        float _flashUntil;

        public static bool IsDead(GameObject go)
        {
            Health h = go != null ? go.GetComponent<Health>() : null;
            return h != null && h.Dead;
        }

        /// <summary>As it was before anything struck it.</summary>
        public void Revive() { Hp = Max; Dead = false; }

        public static Health Give(GameObject go, float hp, string team = null)
        {
            Health h = go.Ensure<Health>();
            h.Max = h.Hp = Mathf.Max(hp, 0.01f);
            h.Dead = false;
            if (team != null) h.Team = team;
            return h;
        }

        /// <summary>
        /// A blow to something. True when its health took it (it flinched, or died and is dealt
        /// with here), so that whatever would ordinarily happen to a struck thing does not.
        /// `from` is where a creature stood that struck it: a battle between two armies is not
        /// told to the user blow by blow, in numbers and lines of text.
        /// </summary>
        public static bool Strike(World world, Rules.Subject subject, Vector3? from = null)
        {
            GameObject go = subject.Object;
            Health h = go != null ? go.GetComponent<Health>() : null;
            if (h == null || h.Dead) return false;
            float amount = subject.Amount > 0f ? subject.Amount : 1f;
            h.Hp = Mathf.Max(0f, h.Hp - amount);
            if (!from.HasValue) Number(world, go.transform.position + Vector3.up * Height(go), amount, false);
            h._flashUntil = Time.time + 0.12f;
            world.Rules.Changed();
            if (h.Hp > 0f)
            {
                Sfx.Play("thunk", go.transform.position, 0.6f, Random.Range(0.9f, 1.15f));
                if (subject.Creature != null) subject.Creature.Flinch(from);
                world.Rules.Fire("hurt", subject);
                return true;
            }
            h.Dead = true;
            SessionLog.Write("die", "asset", subject.Asset, "group", subject.Group);
            world.Rules.Fire("die", subject);
            if (go == null || !h.Dead) return true;      // a `die` rule removed it, or brought it back
            if (!string.IsNullOrEmpty(h.Breaks) && !(subject.Creature != null && subject.Creature.Awaited)) Shatter(world, go, h.Breaks, subject);
            else if (subject.Creature != null) { subject.Creature.StayDown = true; subject.Creature.Knock(go.transform.position - (from ?? (world.Head != null ? world.Head.position : Vector3.zero)), from.HasValue); }
            return true;
        }

        public static void Heal(Rules.Subject subject, float amount)
        {
            Health h = subject.Object != null ? subject.Object.GetComponent<Health>() : null;
            if (h == null || h.Dead) return;
            h.Hp = Mathf.Min(h.Max, h.Hp + amount);
        }

        static void Blow(World world, Rules.Subject s) { if (s.Amount < 0f) Heal(s, -s.Amount); else Strike(world, s); }

        /// <summary>Everything with health within a radius takes the blow, falling off towards the edge, or is healed by a negative one. The user too, if they can be hurt.</summary>
        public static void Area(World world, Vector3 at, float radius, float amount, GameObject except = null, bool routine = false)
        {
            foreach (Creature c in new List<Creature>(Creature.All))
            {
                if (c == null || c.gameObject == except) continue;
                float d = Vector3.Distance(c.transform.position, at);
                if (d > radius) continue;
                Rules.Subject s = Rules.Of(c);
                s.Amount = amount * (1f - 0.6f * d / radius);
                if (c.GetComponent<Health>() != null) Blow(world, s); else if (amount > 0f) c.Struck(c.transform.position - at);
            }
            foreach (Prop p in new List<Prop>(world.Props.All))
            {
                if (p == null || p.gameObject == except || p.GetComponent<Health>() == null) continue;
                float d = Vector3.Distance(p.transform.position, at);
                if (d > radius) continue;
                Rules.Subject s = Rules.Of(p);
                s.Amount = amount * (1f - 0.6f * d / radius);
                Blow(world, s);
            }
            foreach (Hittable h in new List<Hittable>(Hittable.All))
            {
                if (h == null || h.gameObject == except || h.GetComponent<Health>() == null) continue;
                float d = Vector3.Distance(h.transform.position, at);
                if (d > radius) continue;
                Rules.Subject s = Rules.Of(h);
                s.Amount = amount * (1f - 0.6f * d / radius);
                Blow(world, s);
            }
            if (world.Head != null)
            {
                float d = Vector3.Distance(world.Head.position, at);
                if (d < radius) world.Play.HurtPlayer(amount * (1f - 0.6f * d / radius), at, routine);
            }
        }

        static float Height(GameObject go)
        {
            Creature c = go.GetComponent<Creature>();
            if (c != null) return c.Height + 0.25f;
            Collider col = go.GetComponentInChildren<Collider>();
            return col != null ? col.bounds.extents.y + 0.3f : 0.6f;
        }

        /// <summary>A number that rises off what was hit and fades: how much that blow took.</summary>
        static void Number(World world, Vector3 at, float amount, bool heal)
        {
            if (world.Font == null) return;
            var go = new GameObject("Damage");
            go.transform.position = at;
            var tmp = go.AddComponent<TextMeshPro>();
            tmp.font = world.Font;
            tmp.text = (heal ? "+" : "") + (amount >= 10f ? Mathf.RoundToInt(amount).ToString() : amount.ToString("0.#"));
            tmp.fontSize = 2.4f;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = heal ? new Color(0.4f, 1f, 0.5f) : new Color(1f, 0.85f, 0.35f);
            tmp.rectTransform.sizeDelta = new Vector2(2f, 0.6f);
            go.AddComponent<ReadableLabel>().Fades = false;      // Rise fades it
            go.AddComponent<Rise>();
        }

        // ---- things that break

        /// <summary>How fast something must land, or be struck by something loose, to break outright, in metres a second.</summary>
        static float Toughness(string kind)
        {
            switch (kind)
            {
                case "glass": return 2.5f;
                case "stone": return 6f;
                case "metal": return 8f;
                default: return 4.5f;
            }
        }

        public static bool Breakable(GameObject go) => go != null && go.TryGetComponent(out Health h) && !h.Dead && !string.IsNullOrEmpty(h.Breaks);

        /// <summary>Is it something that breaks, going fast enough to?</summary>
        public static bool Shatters(GameObject go, float speed) => speed >= 2.5f && Breakable(go) && speed >= Toughness(go.GetComponent<Health>().Breaks);

        /// <summary>What a knock at this speed takes from something: a whole point or more from what breaks, once it is hard enough.</summary>
        public static float Impact(GameObject go, float speed)
        {
            float knock = speed * 0.25f;
            return Shatters(go, speed) ? Mathf.Max(knock, speed / Toughness(go.GetComponent<Health>().Breaks)) : knock;
        }

        /// <summary>A blast or a crash: what can break nearby is struck, as if hit at this speed; less further off. What cannot is left to whoever calls.</summary>
        public static void Smash(World world, Vector3 at, float radius, float speed, GameObject except = null)
        {
            if (speed < 0.5f) return;
            List<Rules.Subject> near = null;
            void Offer(GameObject go, in Rules.Subject s)
            {
                if (go == except || !Breakable(go)) return;
                float d = float.MaxValue;      // to its nearest side: a wall is as near as its face
                foreach (Collider body in go.GetComponents<Collider>()) d = Mathf.Min(d, Mathf.Sqrt(body.bounds.SqrDistance(at)));
                if (d > radius) return;
                Rules.Subject struck = s;
                struck.Amount = Impact(go, speed * (1f - 0.6f * d / radius));
                (near ??= new List<Rules.Subject>()).Add(struck);
            }
            foreach (Prop p in world.Props.All) if (p != null && !p.Held) Offer(p.gameObject, Rules.Of(p));
            foreach (Hittable h in Hittable.All) if (h != null) Offer(h.gameObject, Rules.Of(h));
            if (near != null) foreach (Rules.Subject s in near) if (s.Object != null) world.Rules.Fire("hit", s);
        }

        /// <summary>Breaks into pieces that tumble away: a crate into planks, a window into shards, a wall into rubble.</summary>
        static void Shatter(World world, GameObject go, string kind, Rules.Subject subject)
        {
            bool any = false;
            Bounds b = new Bounds(go.transform.position, Vector3.zero);
            foreach (Collider c in go.GetComponentsInChildren<Collider>())
            {
                if (!any) b = c.bounds; else b.Encapsulate(c.bounds);
                any = true;
                c.enabled = false;      // the pieces fly from where it stood, not into it
            }
            if (!any || b.size.sqrMagnitude < 0.0001f) b = new Bounds(go.transform.position + Vector3.up * 0.25f, Vector3.one * 0.5f);
            Group g = world.Objects.Get(subject.Group);
            Color tint = subject.Prop != null ? subject.Prop.Tint : g != null ? g.Tint : Color.white;
            AssetDef def = subject.Prop != null ? subject.Prop.Def : subject.Creature != null ? subject.Creature.Def : Library.FindAsset(subject.Asset);
            Vector3 push = subject.Prop != null && subject.Prop.Body != null ? subject.Prop.Body.linearVelocity * 0.4f : Vector3.zero;
            world.Props.Debris.Break(subject.Group, kind, b, def, tint, push);
            Sfx.Play(kind == "glass" ? "glass" : "crash", b.center, 0.9f, Mathf.Clamp(1.3f - b.size.magnitude * 0.12f, 0.6f, 1.3f));
            if (subject.Creature != null) Destroy(go);
            else if (subject.Hit != null) subject.Hit.Remove();
            else if (subject.Prop != null) world.Props.Destroy(subject.Prop);
        }
    }

    /// <summary>Floats up and fades, then is gone. For damage numbers.</summary>
    public sealed class Rise : MonoBehaviour
    {
        float _t;
        TextMeshPro _text;
        void Start() { _text = GetComponent<TextMeshPro>(); }
        void Update()
        {
            _t += Time.deltaTime;
            transform.position += Vector3.up * Time.deltaTime * 0.8f;
            if (_text != null) { Color c = _text.color; c.a = Mathf.Clamp01(1.2f - _t); _text.color = c; }
            if (_t > 1.2f) Destroy(gameObject);
        }
    }

    /// <summary>
    /// Plain scenery that can be hit, pressed and counted: a treasure chest, a lever, a target on a
    /// wall, a building to knock down. Scenery is drawn combined and has no object of its own, so
    /// this sits on the body it is given (ObjectSystem.Solidify) and says which thing it is.
    /// </summary>
    public sealed class Hittable : MonoBehaviour
    {
        public static readonly List<Hittable> All = new List<Hittable>();
        public string Group, Asset;
        public readonly int Number = Rules.NextNumber();
        float _last = -1f;
        bool _gone;

        void OnEnable() { All.Add(this); }
        void OnDisable() { All.Remove(this); }

        void OnCollisionEnter(Collision collision)
        {
            Prop source = collision.collider.GetComponentInParent<Prop>();
            if (source == null || World.Instance == null || Time.time - _last < 0.2f) return;
            float speed = collision.relativeVelocity.magnitude;
            bool shot = source.GroupId == "shot";
            if (!shot && speed < 2.5f && !source.Held) return;
            if (!shot && speed < 1.2f && Health.Breakable(gameObject)) return;      // brushed by what is in the hand
            _last = Time.time;
            Rules.Subject s = Rules.Of(this);
            s.Amount = shot ? source.Damage : source.Held ? Mathf.Max(1f, speed * 0.4f) : Health.Impact(gameObject, speed);
            World.Instance.Rules.Fire("hit", s);
            if (shot && source != null) Destroy(source.gameObject);
        }

        /// <summary>Struck with what is in the hand, which physics says nothing of: neither of the two is moved by it (see Grabber.Strike).</summary>
        public void Blow(float speed)
        {
            if (World.Instance == null || Time.time - _last < 0.1f) return;
            _last = Time.time;
            Rules.Subject s = Rules.Of(this);
            s.Amount = Mathf.Max(1f, speed * 0.4f);
            World.Instance.Rules.Fire("hit", s);
            if (!_gone) World.Instance.Rules.Fire("strike", s);
        }

        /// <summary>A shot that lands without flying there (see Hitscan.cs).</summary>
        public void Shot(float damage)
        {
            if (World.Instance == null || Time.time - _last < 0.2f) return;
            _last = Time.time;
            Rules.Subject s = Rules.Of(this);
            s.Amount = damage;
            World.Instance.Rules.Fire("hit", s);
        }

        /// <summary>This one thing goes, not the whole group it was drawn with.</summary>
        public void Remove()
        {
            if (_gone) return;      // broken, and then a rule said `remove`: once is enough, or its neighbour goes too
            _gone = true;
            World world = World.Instance;
            if (world != null)
            {
                Group g = world.Objects.Get(Group);
                if (g != null)
                {
                    // a travelling thing is one of the group's extras; a standing one is one of its placements
                    if (GetComponent<Mover>() != null) { g.Extras.Remove(gameObject); g.Taken = true; Destroy(gameObject); return; }
                    Vector3 here = transform.position;
                    float above = TryGetComponent(out Footing f) ? f.Above : 0f;
                    int best = -1;
                    float bestD = float.MaxValue;
                    for (int i = 0; i < g.Items.Count; i++)
                    {
                        Vector3 p = g.Items[i].Position;
                        float d = new Vector2(p.x - here.x, p.z - here.z).magnitude;
                        if (d > 0.25f) continue;
                        d += Mathf.Abs(p.y - above);      // one of a stack: this one, not the one under it
                        if (d < bestD) { bestD = d; best = i; }
                    }
                    if (best >= 0) { world.Objects.Take(g, best); return; }
                }
            }
            Destroy(gameObject);
        }
    }
}
