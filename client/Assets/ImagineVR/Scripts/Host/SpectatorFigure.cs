using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ImagineVR
{
    /// <summary>A small explorer drawn during the spectator camera's render. It has no part in the hosted world.</summary>
    sealed class SpectatorFigure
    {
        const float PinSize = 0.06f;        // of how far away it is: a twentieth of the picture's height

        readonly GameObject _root;
        readonly Material _material, _lit;
        readonly MeshRenderer _head, _body, _left, _right, _pin;
        readonly Mesh _leftGlove, _rightGlove, _leftSeen, _rightSeen;      // as others see the hands, and as the wearer does
        readonly List<Mesh> _shapes = new List<Mesh>();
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
            _lit = new Material(Shader.Find("ImagineVR/Lit")) { name = "Spectator hands" };
            _leftGlove = Shape("LeftHand", Hand(false));
            _rightGlove = Shape("RightHand", Hand(true));
            _leftSeen = Shape("left as seen", Rig.HandShape(false));
            _rightSeen = Shape("right as seen", Rig.HandShape(true));
            _head = Part("Head", Shape("Head", Head()));
            _body = Part("Body", Shape("Body", Body()));
            _left = Part("LeftHand", _leftGlove);
            _right = Part("RightHand", _rightGlove);
            _pin = Part("Pin", Shape("Pin", Pin()));
            _parts = new[] { _head, _body, _left, _right, _pin };
            Hide();
        }

        Mesh Shape(string name, MeshBuilder shape)
        {
            Mesh mesh = shape.Build("Spectator " + name);
            _shapes.Add(mesh);
            return mesh;
        }

        MeshRenderer Part(string name, Mesh shape)
        {
            var part = new GameObject(name);
            part.transform.SetParent(_root.transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = shape;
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

        /// <summary>From above a person is a speck. It stands with its tip on their head and is one unit high.</summary>
        static MeshBuilder Pin()
        {
            var mesh = new MeshBuilder();
            mesh.Col("#202C3D").Cyl(Vector3.zero, 0.02f, 0.2f, 0.55f, 10);
            mesh.Col("#FF8A4C").Sphere(new Vector3(0f, 0.7f, 0f), 0.3f);
            return mesh;
        }

        /// <param name="from">Where it is looked at from.</param>
        public void Place(Proxy wearer, SpectatorCamera.ViewMode mode, Vector3 from, float dt)
        {
            bool eyes = mode == SpectatorCamera.ViewMode.Eyes, above = mode == SpectatorCamera.ViewMode.Tabletop;
            _root.SetActive(true);
            _pin.gameObject.SetActive(above);
            if (above)
            {
                Vector3 tip = wearer.Head.position + Vector3.up * 0.25f;
                _pin.transform.SetPositionAndRotation(tip, Quaternion.identity);
                _pin.transform.localScale = Vector3.one * Mathf.Max(0.4f, Vector3.Distance(from, tip) * PinSize);
            }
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
            Match(_left, wearer.LeftHand, wearer.Is.Left.Tracked, eyes ? _leftSeen : _leftGlove, eyes);
            Match(_right, wearer.RightHand, wearer.Is.Right.Tracked, eyes ? _rightSeen : _rightGlove, eyes);
        }

        void Match(MeshRenderer part, Transform hand, bool tracked, Mesh shape, bool eyes)
        {
            part.gameObject.SetActive(tracked);
            if (!tracked) return;
            part.transform.SetPositionAndRotation(hand.position, hand.rotation);
            part.GetComponent<MeshFilter>().sharedMesh = shape;
            part.sharedMaterial = eyes ? _lit : _material;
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
            foreach (Mesh shape in _shapes) Object.Destroy(shape);
            Object.Destroy(_material);
            Object.Destroy(_lit);
        }
    }
}
