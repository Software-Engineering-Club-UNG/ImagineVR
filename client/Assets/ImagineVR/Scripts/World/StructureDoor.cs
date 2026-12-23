using UnityEngine;

namespace ImagineVR
{
    /// <summary>A controlled hinge, not a loose grabbable prop. Blocks passage while closed.</summary>
    public sealed class StructureDoor : MonoBehaviour
    {
        public string Id { get; private set; }
        public bool Open => angle > 45;
        public bool WantsOpen { get; private set; }
        float angle, highlightedAt = -10;
        bool lit;
        /// <summary>How many times any door has asked physics whether its way is clear: a settled one should not.</summary>
        internal static int Checks;
        BoxCollider box;
        Mesh mesh;
        MeshRenderer visual;
        MaterialPropertyBlock properties;
        readonly Collider[] blockers = new Collider[32];
        public void Init(string id, Material material, Color color)
        {
            Id = id;
            baseYaw = transform.localEulerAngles.y;
            properties = new MaterialPropertyBlock();
            var mb = new MeshBuilder(); mb.Col(color).Box(new Vector3(0.6f, 1.08f, 0), new Vector3(1.16f, 2.16f, 0.12f));
            mb.Col("#B49B63").Box(new Vector3(1.05f, 1, -0.09f), new Vector3(0.08f, 0.08f, 0.1f));
            mesh = mb.Build("Door"); gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            visual = gameObject.AddComponent<MeshRenderer>(); visual.sharedMaterial = material;
            box = gameObject.AddComponent<BoxCollider>(); box.center = new Vector3(0.6f, 1.08f, 0); box.size = new Vector3(1.16f, 2.16f, 0.12f);
            Paint();
        }
        public void Set(string state)
        {
            WantsOpen = state == "toggle" ? !WantsOpen : state == "open";
            Sfx.Play("tap", transform.position, 0.35f);
            SessionLog.Write("door", "id", Id, "requested", WantsOpen ? "open" : "closed");
        }
        public void Snap(bool open)
        {
            WantsOpen = open;
            angle = open ? 90 : 0;
            transform.localRotation = Quaternion.Euler(0, baseYaw - angle, 0);
        }
        /// <summary>The middle of the doorway it closes, and the way it swings: out of the room it belongs to.</summary>
        public Vector3 Way(out Vector3 swings)
        {
            Quaternion shut = transform.parent.rotation * Quaternion.Euler(0, baseYaw, 0);
            swings = shut * Vector3.forward;
            return transform.position + shut * new Vector3(0.6f, 0, 0);
        }
        public void Highlight() { highlightedAt = Time.time; }
        public bool Advance(float dt)
        {
            float target = WantsOpen ? 90 : 0;
            // where it was asked to be: nothing moves, so there is nothing to be in the way of
            if (angle == target) return true;
            float next = Mathf.MoveTowards(angle, target, dt * 120);
            Quaternion baseRotation = transform.parent.rotation * Quaternion.Euler(0, baseYaw, 0);
            Quaternion q = baseRotation * Quaternion.Euler(0, -next, 0);
            Vector3 centre = transform.position + q * box.center;
            Checks++;
            Physics.SyncTransforms();
            int n = Physics.OverlapBoxNonAlloc(centre, box.size / 2 + Vector3.one * 0.04f, blockers, q, ~0, QueryTriggerInteraction.Ignore);
            bool blocked = n == blockers.Length;
            for (int i = 0; i < n; i++)
                if (blockers[i] != box && (blockers[i] is CharacterController || blockers[i].GetComponentInParent<Rig>() != null || blockers[i].attachedRigidbody != null)) blocked = true;
            if (!blocked) { angle = next; transform.localRotation = Quaternion.Euler(0, baseYaw - angle, 0); }
            return !blocked;
        }
        float baseYaw;
        void Update()
        {
            Advance(Time.deltaTime);
            if (lit != Time.time - highlightedAt < 0.1f) { lit = !lit; Paint(); }
        }
        void Paint()
        {
            properties.SetColor("_Tint", lit ? new Color(1.25f, 1.15f, 0.75f) : Color.white);
            properties.SetFloat("_Appear", 1); properties.SetFloat("_Sway", 0); visual.SetPropertyBlock(properties);
        }
        void OnDestroy() { if (mesh != null) Destroy(mesh); }
    }
}
