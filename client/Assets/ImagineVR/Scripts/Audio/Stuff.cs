using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>Which thing a body of scenery is: put on it when it is made solid, so that a knock on it sounds right.</summary>
    public sealed class MadeOf : MonoBehaviour { public AssetDef Def; }

    /// <summary>
    /// Works out what things are made of from what is already known of them: a tagged surface, what
    /// they break as, the finish on their mesh, and the words of their name and tags.
    /// </summary>
    public static class StuffSense
    {
        static readonly Dictionary<AssetDef, Stuff> Known = new Dictionary<AssetDef, Stuff>();
        static readonly Dictionary<string, Stuff> Names = new Dictionary<string, Stuff>();
        static readonly List<Vector2> Uv = new List<Vector2>();

        /// <summary>Words that say the material itself; these beat words that only say what the thing is.</summary>
        static readonly Dictionary<string, Stuff> Materials = Words(
            Stuff.Wood, "wood wooden timber plank bamboo cardboard",
            Stuff.Metal, "metal metallic steel iron copper brass bronze tin chrome gold golden silver aluminium aluminum",
            Stuff.Glass, "glass crystal ice porcelain ceramic",
            Stuff.Stone, "stone rock brick concrete marble granite clay",
            Stuff.Rubber, "rubber plastic inflatable vinyl",
            Stuff.Soft, "cloth fabric plush wool cotton paper snow straw felt leather",
            Stuff.Water, "water");

        static readonly Dictionary<string, Stuff> Things = Words(
            Stuff.Wood, "crate box barrel cask log table chair bench fence pallet tree stump domino bat guitar piano door boat raft pin block bookshelf shelf desk ramp",
            Stuff.Metal, "car truck bus train plane tank robot sword shield anvil chain pipe can coin key trophy gun rifle pistol blaster armor armour bicycle bike bucket pan pot hammer wrench bell drone rocket",
            Stuff.Glass, "bottle vase window mirror jar lantern lamp bulb goblet",
            Stuff.Stone, "boulder statue sculpture pillar column wall castle tower pebble gravestone tombstone bowling meteor",
            Stuff.Rubber, "ball tire tyre wheel balloon trampoline duck frisbee puck",
            Stuff.Soft, "pillow teddy cushion bed sofa couch rug carpet hay bale flag tent leaf leaves flower mushroom cake bread doll kite",
            Stuff.Flesh, "person man woman child human animal dog cat horse cow pig sheep fish bird zombie meat apple pumpkin fruit melon");

        static Dictionary<string, Stuff> Words(params object[] pairs)
        {
            var words = new Dictionary<string, Stuff>();
            for (int i = 0; i < pairs.Length; i += 2)
                foreach (string word in ((string)pairs[i + 1]).Split(' ')) words[word] = (Stuff)pairs[i];
            return words;
        }

        /// <summary>The name of a surface or a ground material, or what something `breaks` as.</summary>
        public static Stuff OfName(string name, Stuff fallback = Stuff.Stone)
        {
            switch (name)
            {
                case "wood": case "crate": return Stuff.Wood;
                case "metal": return Stuff.Metal;
                case "glass": case "ice": return Stuff.Glass;
                case "stone": case "rock": case "asphalt": case "concrete": case "marble": case "gravel": case "cobble": case "lava_rock": return Stuff.Stone;
                case "rubber": return Stuff.Rubber;
                case "grass": case "dry_grass": case "forest_floor": case "green": case "fairway": case "dirt": case "sand": case "snow": case "mud":
                case "swamp": case "moon": case "mars": case "felt": case "carpet": return Stuff.Soft;
                case "water": return Stuff.Water;
                default: return fallback;
            }
        }

        public static Tread TreadOf(string surface)
        {
            switch (surface)
            {
                case "wood": return Tread.Wood;
                case "metal": return Tread.Metal;
                case "glass": case "ice": return Tread.Ice;
                case "grass": case "dry_grass": case "forest_floor": case "green": case "fairway": case "swamp": return Tread.Grass;
                case "sand": case "moon": case "mars": return Tread.Sand;
                case "snow": return Tread.Snow;
                case "gravel": case "dirt": case "lava_rock": return Tread.Gravel;
                case "felt": case "carpet": case "rubber": case "mud": return Tread.Soft;
                case "water": return Tread.Water;
                default: return Tread.Stone;
            }
        }

        public static Tread TreadOn(Stuff s)
        {
            switch (s)
            {
                case Stuff.Wood: return Tread.Wood;
                case Stuff.Metal: return Tread.Metal;
                case Stuff.Glass: return Tread.Ice;
                case Stuff.Stone: return Tread.Stone;
                case Stuff.Water: return Tread.Water;
                default: return Tread.Soft;
            }
        }

        /// <summary>Which of two materials a scrape or a roll between them sounds of: what deadens wins, then what rings most.</summary>
        public static Stuff Rubbing(Stuff a, Stuff b)
        {
            if (a == Stuff.Water || b == Stuff.Water) return Stuff.Water;
            if (a == Stuff.Soft || b == Stuff.Soft || a == Stuff.Flesh || b == Stuff.Flesh) return Stuff.Soft;
            if (a == Stuff.Rubber || b == Stuff.Rubber) return Stuff.Rubber;
            if (a == Stuff.Metal || b == Stuff.Metal) return Stuff.Metal;
            if (a == Stuff.Glass || b == Stuff.Glass) return Stuff.Glass;
            return a == Stuff.Stone || b == Stuff.Stone ? Stuff.Stone : Stuff.Wood;
        }

        /// <summary>A kind of asset: worked out once and remembered.</summary>
        public static Stuff Of(AssetDef def)
        {
            if (def == null) return Stuff.Wood;
            if (!Known.TryGetValue(def, out Stuff s)) Known[def] = s = Work(def);
            return s;
        }

        static Stuff Work(AssetDef def)
        {
            string[] id = (def.Id ?? "").ToLowerInvariant().Split('_', ' ', '-');
            if (Find(Materials, id, out Stuff s)) return s;
            if (Finished(def, out s)) return s;
            if (Find(Things, id, out s)) return s;
            if (def.Category == "people" || def.Category == "animals") return Stuff.Flesh;
            if (def.Category == "vehicles") return Stuff.Metal;
            if (Find(Materials, def.Tags, out s) || Find(Things, def.Tags, out s)) return s;
            string[] desc = (def.Desc ?? "").ToLowerInvariant().Split(' ', ',', '.');
            return Find(Materials, desc, out s) || Find(Things, desc, out s) ? s : Stuff.Wood;
        }

        /// <summary>The last word that is known: in "bowling_ball" or "brick_house" the noun comes last.</summary>
        static bool Find(Dictionary<string, Stuff> words, string[] of, out Stuff s)
        {
            // except that a bowling ball is no rubber one
            if (words == Things && System.Array.IndexOf(of, "bowling") >= 0 && System.Array.IndexOf(of, "ball") >= 0) { s = Stuff.Stone; return true; }
            for (int i = of.Length - 1; i >= 0; i--) if (words.TryGetValue(of[i], out s)) return true;
            s = Stuff.Wood;
            return false;
        }

        /// <summary>The finish on most of its mesh, when that finish says what it is made of.</summary>
        static bool Finished(AssetDef def, out Stuff s)
        {
            s = Stuff.Wood;
            Mesh mesh = def.Mesh;
            if (!Finishes.On(mesh) || !mesh.isReadable) return false;
            mesh.GetUVs(1, Uv);
            System.Span<int> votes = stackalloc int[Clatter.Stuffs];
            for (int i = 0; i < Uv.Count; i++)
            {
                switch (Finishes.Names[Mathf.Min((int)(Finishes.Plain(Uv[i].y)), Finishes.Names.Length - 1)])
                {
                    case "wood": votes[(int)Stuff.Wood]++; break;
                    case "metal": case "chrome": votes[(int)Stuff.Metal]++; break;
                    case "glass": votes[(int)Stuff.Glass]++; break;
                    case "stone": votes[(int)Stuff.Stone]++; break;
                    case "rubber": votes[(int)Stuff.Rubber]++; break;
                    case "cloth": votes[(int)Stuff.Soft]++; break;
                    case "skin": votes[(int)Stuff.Flesh]++; break;
                }
            }
            int best = 0;
            for (int i = 1; i < votes.Length; i++) if (votes[i] > votes[best]) best = i;
            if (votes[best] * 3 < Uv.Count) return false;
            s = (Stuff)best;
            return true;
        }

        /// <summary>A loose thing: what its spawn said of it comes before what its kind is.</summary>
        public static Stuff Of(Prop p)
        {
            if (p.TryGetComponent(out SurfaceTag tag) && Named(tag.Name, out Stuff s)) return s;
            if (p.TryGetComponent(out Health health) && Named(health.Breaks, out s)) return s;
            return Of(p.Def);
        }

        static bool Named(string name, out Stuff s)
        {
            s = Stuff.Wood;
            if (string.IsNullOrEmpty(name)) return false;
            if (!Names.TryGetValue(name, out s))
            {
                s = OfName(name, Stuff.Wood);
                if (s == Stuff.Wood && name != "wood" && name != "crate") return false;    // `any`, or a word nobody knows
                Names[name] = s;
            }
            return true;
        }

        /// <summary>Whatever was run into: a thing, a creature, scenery, a wall or the ground.</summary>
        public static Stuff Of(World world, Collider c, Vector3 at)
        {
            if (c == null) return Stuff.Stone;
            Prop prop = c.GetComponentInParent<Prop>();
            if (prop != null) return Of(prop);
            Creature creature = c.GetComponentInParent<Creature>();
            if (creature != null) return Of(creature.Def) == Stuff.Metal ? Stuff.Metal : Stuff.Flesh;
            if (world != null && !float.IsNaN(world.Terrain.WaterY) && at.y < world.Terrain.WaterY) return Stuff.Water;
            SurfaceTag tag = c.GetComponentInParent<SurfaceTag>();
            if (tag != null && Named(tag.Name, out Stuff s)) return s;
            if (c.TryGetComponent(out Health health) && Named(health.Breaks, out s)) return s;
            if (c.TryGetComponent(out MadeOf made)) return Of(made.Def);
            if (c.TryGetComponent(out Hittable hit)) return Of(Library.FindAsset(hit.Asset));
            if (c.GetComponentInParent<StructureDoor>() != null || world != null && world.Structures.Owns(c)) return OfTheme(world != null ? world.Structures.Theme : null);
            if (c is CharacterController) return Stuff.Flesh;
            if (world != null && c is MeshCollider) return OfName(world.Terrain.MaterialAt(at.x, at.z));
            return Stuff.Stone;
        }

        public static Stuff OfTheme(string theme) => theme == "house" ? Stuff.Wood : theme == "sci_fi" ? Stuff.Metal : Stuff.Stone;
    }
}
