using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ImagineVR
{
    /// <summary>
    /// Takes the picture when a camera in a hand is used: what its lens sees of the world, and nothing of what the app puts before the player's eyes. It is taken where the
    /// player is. Alone that is this app; in the Mac's world it is the headset, and the Mac only says that a camera was used (docs/hosted-play.md, "What is seen and heard once").
    /// The newest five are kept among the app's own files. Where that is, is told to nobody and written in no log: it has the name of whoever owns the computer in it.
    /// So that they know what they have caught, the picture hangs over the hand for a few seconds.
    /// </summary>
    public sealed class Photos : MonoBehaviour
    {
        public const int Kept = 5, Width = 1024, Height = 768;
        const float Fov = 55f, Near = 0.02f;
        const float Stays = 5f, Comes = 0.3f, Leaves = 0.25f, Develops = 1f;        // seconds
        const float Wide = 0.16f, Tall = Wide * Height / Width, Above = 0.23f;      // metres

        sealed class Shot { public RenderTexture Seen; public bool Read, Gone; }

        Rig _rig;
        Terminal _terminal;
        Func<World> _world;
        Camera _eye;
        Shot _shown;
        Transform _card, _hand;
        Material _picture;
        Mesh _frame, _face;
        float _since;
        int _slot = -1, _reading;
        readonly List<Task> _writing = new List<Task>();
        readonly List<Renderer> _hidden = new List<Renderer>();

        /// <summary>It goes beside what the app puts up for the player: whatever is under this object, but for the world itself, is in no picture.</summary>
        public void Init(Rig rig, Terminal terminal, Func<World> world) { (_rig, _terminal, _world) = (rig, terminal, world); }

        /// <summary>The picture that hangs over the hand, or null.</summary>
        public Texture Shown => _shown?.Seen;

        /// <summary>The camera in that hand was used.</summary>
        public void Take(bool right)
        {
            World world = _world();
            Grabber hand = right ? _rig.RightGrabber : _rig.LeftGrabber;
            Prop camera = hand != null ? hand.Held : null;
            // it may have been let go of before the Mac's word came; and nobody looks at pictures as fast as a disk that is slower than they press
            if (world == null || camera == null || camera.Def.Lens is not Vector3 lens || _reading + _writing.Count >= Kept - 1) return;
            var shot = new Shot { Seen = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "Photo", antiAliasing = 4 } };
            Draw(shot.Seen, camera.Visual.TransformPoint(lens), camera.Visual.rotation, world, camera);
            _rig.Haptic(right, 0.5f, 0.05f);
            Show(shot, hand.transform, world);
            _reading++;
            if (!SystemInfo.supportsAsyncGPUReadback) { Has(shot, Pixels(shot.Seen)); return; }
            // (read from one with smooth edges, each of the samples of a pixel would come as a pixel of its own)
            RenderTexture plain = RenderTexture.GetTemporary(Width, Height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(shot.Seen, plain);
            AsyncGPUReadback.Request(plain, 0, GraphicsFormat.R8G8B8A8_SRGB, got =>
            {
                RenderTexture.ReleaseTemporary(plain);
                Has(shot, got.hasError ? null : got.GetData<byte>().ToArray());
            });
        }

        /// <summary>The picture over the hand goes: something else is before them now. It is kept all the same.</summary>
        public void Away()
        {
            if (_card != null) _card.gameObject.SetActive(false);
            if (_shown == null) return;
            _shown.Gone = true;
            LetGo(_shown);
            _shown = null;
        }

        void Draw(RenderTexture into, Vector3 at, Quaternion turn, World world, Prop camera)
        {
            if (_eye == null)
            {
                _eye = new GameObject("Photo eye").AddComponent<Camera>();
                _eye.transform.SetParent(transform, false);
                _eye.enabled = false;
                _eye.stereoTargetEye = StereoTargetEyeMask.None;
                _eye.allowHDR = false;
                _eye.fieldOfView = Fov;
                _eye.nearClipPlane = Near;
            }
            Camera own = _rig.Cam;
            (_eye.clearFlags, _eye.backgroundColor, _eye.farClipPlane) = (own.clearFlags, own.backgroundColor, own.farClipPlane);
            _eye.cullingMask = own.cullingMask & ~(1 << HostLook.Layer);
            _eye.transform.SetPositionAndRotation(at, turn);
            foreach (Transform each in transform) if (each != world.transform) Hide(each);
            Hide(_rig.Head);
            Hide(camera.transform);
            _eye.targetTexture = into;
            try { _eye.Render(); }
            finally
            {
                _eye.targetTexture = null;
                foreach (Renderer each in _hidden) if (each != null) each.forceRenderingOff = false;
                _hidden.Clear();
            }
        }

        void Hide(Transform all)
        {
            foreach (Renderer each in all.GetComponentsInChildren<Renderer>())
            {
                if (each.forceRenderingOff) continue;       // that is somebody else's wish, and not ours to end
                each.forceRenderingOff = true;
                _hidden.Add(each);
            }
        }

        // ------------------------------------------------------------------ to be kept

        static byte[] Pixels(RenderTexture seen)
        {
            RenderTexture before = RenderTexture.active;
            RenderTexture.active = seen;
            var copy = new Texture2D(seen.width, seen.height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, seen.width, seen.height), 0, 0);
            RenderTexture.active = before;
            byte[] pixels = copy.GetRawTextureData();
            Destroy(copy);
            return pixels;
        }

        void Has(Shot shot, byte[] pixels)
        {
            _reading--;
            shot.Read = true;
            LetGo(shot);
            string folder = ImagineApp.Data, path = Path.Combine(folder, Name(Next(folder)));
            _writing.Add(Task.Run(() =>
            {
                if (pixels == null) throw new InvalidDataException();
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;     // the world leaves in it how much shines through, which would be holes in the picture
                Saves.WriteBytesAtomic(folder, path, ImageConversion.EncodeArrayToPNG(pixels, GraphicsFormat.R8G8B8A8_SRGB, Width, Height), keepBefore: false);
            }));
        }

        static string Name(int slot) => "ImagineVR-photo-" + slot + ".png";

        /// <summary>The place of the oldest, or one that is still free: also after a new start, which must not cost them the newest.</summary>
        int Next(string folder)
        {
            if (_slot < 0)
            {
                DateTime newest = DateTime.MinValue;
                for (int i = 0; i < Kept; i++)
                {
                    var file = new FileInfo(Path.Combine(folder, Name(i)));
                    if (file.Exists && file.LastWriteTimeUtc >= newest) (_slot, newest) = (i, file.LastWriteTimeUtc);
                }
            }
            return _slot = (_slot + 1) % Kept;
        }

        void Update()
        {
            for (int i = _writing.Count - 1; i >= 0; i--)
            {
                Task each = _writing[i];
                if (!each.IsCompleted) continue;
                _writing.RemoveAt(i);
                Exception wrong = each.Exception?.GetBaseException();
                SessionLog.Write("photo", "what", wrong == null ? "saved" : "not_saved", "error", wrong?.GetType().Name);
                _terminal.Note(wrong == null ? "Photo saved on this " + (_rig.XrActive ? "headset." : "computer.")
                    : Saves.IsDiskFull(wrong) ? "The photo could not be saved: there is no room left for it." : "The photo could not be saved.");
            }
        }

        // ------------------------------------------------------------------ to be looked at

        void Show(Shot shot, Transform hand, World world)
        {
            Away();
            Shader shader = Shader.Find("ImagineVR/Picture");
            if (shader == null) { shot.Gone = true; return; }
            if (_card == null)
            {
                _card = new GameObject("Photo").transform;
                _card.SetParent(transform, false);
                var mb = new MeshBuilder();
                mb.Col(Pal.Cream).BevelBox(new Vector3(0f, -0.007f, 0.003f), new Vector3(Wide + 0.014f, Tall + 0.028f, 0.005f), 0.0015f);
                Part("Frame", _frame = mb.Build("Photo frame"));
                _face = new Mesh { name = "Photo" };
                _face.vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(-0.5f, 0.5f), new Vector3(0.5f, 0.5f), new Vector3(0.5f, -0.5f) };
                _face.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
                _face.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
                _face.triangles = new[] { 0, 1, 2, 0, 2, 3 };
                _picture = new Material(shader) { name = "Photo" };
                Transform face = Part("Picture", _face, _picture);
                face.localScale = new Vector3(Wide, Tall, 1f);
                face.localPosition = new Vector3(0f, 0f, -0.0005f);
            }
            _card.Find("Frame").GetComponent<MeshRenderer>().sharedMaterial = world.Objects.LitMaterial;
            _picture.mainTexture = shot.Seen;
            (_shown, _hand, _since) = (shot, hand, Time.unscaledTime);
            _card.gameObject.SetActive(true);
            Hang();
        }

        Transform Part(string name, Mesh mesh, Material material = null)
        {
            var part = new GameObject(name);
            part.transform.SetParent(_card, false);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var looks = part.AddComponent<MeshRenderer>();
            looks.sharedMaterial = material;
            looks.shadowCastingMode = ShadowCastingMode.Off;
            return part.transform;
        }

        void LateUpdate()
        {
            if (_shown == null) return;
            if (_hand == null || Time.unscaledTime - _since > Stays) Away();
            else Hang();
        }

        void Hang()
        {
            float t = Time.unscaledTime - _since;
            Vector3 at = _hand.position + Vector3.up * Above, from = at - _rig.Head.position;
            _card.SetPositionAndRotation(at, from.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(from) : _rig.Head.rotation);
            _card.localScale = Vector3.one * Mathf.Max(0.001f, Mathf.SmoothStep(0f, 1f, t / Comes) * Mathf.SmoothStep(0f, 1f, (Stays - t) / Leaves));
            _picture.SetFloat("_Fade", Mathf.SmoothStep(0f, 1f, (t - Comes) / Develops));
        }

        static void LetGo(Shot shot)
        {
            if (!shot.Read || !shot.Gone || shot.Seen == null) return;
            shot.Seen.Release();
            Destroy(shot.Seen);
        }

        void OnDestroy()
        {
            if (_reading > 0) AsyncGPUReadback.WaitAllRequests();
            Away();
            Destroy(_picture);
            Destroy(_frame);
            Destroy(_face);
        }
    }
}
