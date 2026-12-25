using UnityEngine;
using UnityEngine.Rendering;

namespace ImagineVR
{
    /// <summary>A small explorer drawn during the spectator camera's render. It has no part in the hosted world.</summary>
    sealed class SpectatorFigure
    {
        readonly GameObject _root;
        readonly Material _material;
        readonly MeshRenderer _head, _body, _left, _right;
        readonly MeshRenderer[] _parts;
        bool _standing;
        uint _cut;
        int _ride;
        float _yaw;

        public SpectatorFigure(Transform parent)
        {
            _root = new GameObject("Spectator wearer");
            _root.transform.SetParent(parent, false);
            _material = new Material(Shader.Find("ImagineVR/Unlit")) { name = "Spectator wearer" };
            _head = Part("Head", Head());
            _body = Part("Body", Body());
            _left = Part("LeftHand", Hand(false));
            _right = Part("RightHand", Hand(true));
            _parts = new[] { _head, _body, _left, _right };
            Hide();
        }

        MeshRenderer Part(string name, MeshBuilder shape)
        {
            var part = new GameObject(name);
            part.transform.SetParent(_root.transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = shape.Build("Spectator " + name);
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.forceRenderingOff = true;
            return renderer;
        }

        static MeshBuilder Head()
        {
            var mesh = new MeshBuilder();
            mesh.Col("#B97551").Sphere(new Vector3(0f, -0.012f, -0.018f), new Vector3(0.138f, 0.162f, 0.135f));
            mesh.Col("#2B3545").BevelBox(new Vector3(0f, 0.046f, -0.035f), new Vector3(0.282f, 0.061f, 0.255f), 0.025f);
            mesh.Col("#FFF1DC").BevelBox(new Vector3(0f, 0.028f, 0.094f), new Vector3(0.308f, 0.174f, 0.156f), 0.036f);
            mesh.Col("#202C3D").BevelBox(new Vector3(0f, 0.029f, 0.174f), new Vector3(0.264f, 0.128f, 0.047f), 0.02f);
            mesh.Col("#79DADE").BevelBox(new Vector3(0f, 0.031f, 0.199f), new Vector3(0.106f, 0.018f, 0.009f), 0.004f);
            return mesh;
        }

        static MeshBuilder Body()
        {
            var mesh = new MeshBuilder();
            mesh.Col("#D28B64").Cyl(new Vector3(0f, -0.273f, 0f), 0.065f, 0.065f, 0.13f);
            mesh.Col("#DC7046").BevelBox(new Vector3(0f, -0.48f, -0.02f), new Vector3(0.34f, 0.47f, 0.25f), 0.05f, 1.25f);
            mesh.Col("#FFD796").BevelBox(new Vector3(0f, -0.255f, -0.018f), new Vector3(0.18f, 0.083f, 0.18f), 0.025f);
            mesh.Col("#28364B").BevelBox(new Vector3(0f, -0.465f, -0.184f), new Vector3(0.272f, 0.325f, 0.16f), 0.045f);
            mesh.Col("#FBBE72").BevelBox(new Vector3(0f, -0.396f, -0.263f), new Vector3(0.218f, 0.065f, 0.025f), 0.01f);
            mesh.Col("#374557").BevelBox(new Vector3(0f, -0.76f, -0.025f), new Vector3(0.332f, 0.17f, 0.237f), 0.034f);
            foreach (int side in new[] { -1, 1 })
            {
                mesh.Col("#E78752").BevelBox(new Vector3(side * 0.192f, -0.336f, -0.016f), new Vector3(0.122f, 0.177f, 0.218f), 0.043f);
                mesh.Col("#394B60").BevelBox(new Vector3(side * 0.093f, -1.073f, -0.039f), new Vector3(0.14f, 0.55f, 0.18f), 0.031f, 1.15f);
                mesh.Col("#242D3B").BevelBox(new Vector3(side * 0.093f, -1.422f, 0.012f), new Vector3(0.16f, 0.18f, 0.29f), 0.044f);
                mesh.Col("#F4CC9B").BevelBox(new Vector3(side * 0.093f, -1.5f, 0.012f), new Vector3(0.16f, 0.045f, 0.29f), 0.012f);
            }
            return mesh;
        }

        static MeshBuilder Hand(bool right)
        {
            float thumb = right ? -0.043f : 0.043f;
            var mesh = new MeshBuilder();
            mesh.Col("#243245").BevelBox(new Vector3(0f, -0.013f, -0.019f), new Vector3(0.103f, 0.105f, 0.143f), 0.028f);
            mesh.Col("#394B60").Sphere(new Vector3(thumb, -0.001f, 0.015f), new Vector3(0.028f, 0.031f, 0.047f), 0);
            mesh.Col(right ? "#F9AB6A" : "#77CCD6").BevelBox(new Vector3(0f, -0.011f, -0.072f), new Vector3(0.107f, 0.108f, 0.036f), 0.017f);
            return mesh;
        }

        public void Place(Proxy wearer, bool eyes, float dt)
        {
            _root.SetActive(true);
            _head.gameObject.SetActive(!eyes);
            _body.gameObject.SetActive(!eyes);
            Transform head = wearer.Head;
            if (!eyes)
            {
                _head.transform.SetPositionAndRotation(head.position, head.rotation);
                bool cut = !_standing || _cut != wearer.PoseCut || _ride != wearer.Ride;
                float yaw = wearer.transform.eulerAngles.y;
                _yaw = Mathf.LerpAngle(_yaw, yaw, cut ? 1f : 1f - Mathf.Exp(-dt * 5f));
                _body.transform.SetPositionAndRotation(head.position, Quaternion.Euler(0f, _yaw, 0f));
                _body.transform.localScale = new Vector3(1f, Mathf.Clamp(head.localPosition.y / 1.52f, 0.42f, 1.3f), 1f);
            }
            (_standing, _cut, _ride) = (!eyes, wearer.PoseCut, wearer.Ride);
            Match(_left, wearer.LeftHand, wearer.Is.Left.Tracked);
            Match(_right, wearer.RightHand, wearer.Is.Right.Tracked);
        }

        static void Match(MeshRenderer part, Transform hand, bool tracked)
        {
            part.gameObject.SetActive(tracked);
            if (tracked) part.transform.SetPositionAndRotation(hand.position, hand.rotation);
        }

        public void Hide()
        {
            _standing = false;
            _root.SetActive(false);
        }

        public void Draw(Camera camera)
        {
            foreach (MeshRenderer part in _parts) part.forceRenderingOff = false;
            try { camera.Render(); }
            finally { foreach (MeshRenderer part in _parts) part.forceRenderingOff = true; }
        }

        public void Release()
        {
            foreach (MeshRenderer part in _parts)
                if (part != null) Object.Destroy(part.GetComponent<MeshFilter>().sharedMesh);
            Object.Destroy(_material);
        }
    }
}
