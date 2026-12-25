using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ImagineVR
{
    /// <summary>
    /// The shape of the scenery near the toy car (#289). Most of it has no body in the world, and one that has is a box round all of it: people go through a tree, and
    /// nothing rests on the eaves of a house. A car as long as a shoe has to drive round the trunk, on the table and down the roof. So what stands near it has its true shape
    /// in a place of its own for that, where nobody else feels for anything: the world is not a stone the heavier for it.
    /// </summary>
    sealed class RoverGround : IDisposable
    {
        /// <summary>How far from the car it is known, and how far the car may go, in metres and in steps, before that is looked at anew.</summary>
        const float Reach = 3f, Moves = 0.8f;
        const int Steps = 45;
        /// <summary>What is smaller than that, in metres, it drives through: a flower.</summary>
        const float Small = 0.2f;

        static int _many;
        readonly World _world;
        readonly Scene _scene;
        readonly Dictionary<int, GameObject> _has = new Dictionary<int, GameObject>();
        readonly HashSet<int> _near = new HashSet<int>();
        readonly List<int> _gone = new List<int>();
        Vector3 _at;
        int _step;

        /// <summary>To be asked what is there. It is never set going.</summary>
        public readonly PhysicsScene There;

        public RoverGround(World world)
        {
            _world = world;
            _scene = SceneManager.CreateScene("The rover's ground " + ++_many, new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            There = _scene.GetPhysicsScene();
        }

        /// <summary>Whether this is known here by its true shape, so that its body in the world is not to be looked at.</summary>
        public static bool Knows(Collider body) => body.TryGetComponent(out MadeOf _);

        /// <summary>Once in each step.</summary>
        public void Look(Vector3 at)
        {
            if (_step-- > 0 && (at - _at).sqrMagnitude < Moves * Moves) return;
            (_step, _at) = (Steps, at);
            _near.Clear();
            foreach (Group g in _world.Objects.Groups)
            {
                if (g.Removing || g.Id.StartsWith(World.Cover, StringComparison.Ordinal)) continue;
                AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
                if (def != null && def.Airborne) continue;
                foreach (Placement p in g.Items)
                {
                    if (p.Mesh == null || !p.Grounded) continue;
                    Vector3 scale = p.Scale * g.Scale, size = Vector3.Scale(p.Mesh.bounds.size, scale), middle = p.Position + p.Rotation * Vector3.Scale(p.Mesh.bounds.center, scale);
                    if (Mathf.Max(size.x, size.z) < Small || new Vector2(middle.x - at.x, middle.z - at.z).magnitude > Reach + size.magnitude * 0.5f) continue;
                    _near.Add(p.Number);
                    Vector3 foot = _world.Objects.Foot(p.Position, p.OnWater);
                    if (_has.TryGetValue(p.Number, out GameObject there))
                    {
                        Transform is_ = there.transform;
                        if (is_.position == foot && is_.rotation == p.Rotation && is_.localScale == scale && there.GetComponent<MeshCollider>().sharedMesh == p.Mesh) continue;
                        UnityEngine.Object.DestroyImmediate(there);
                    }
                    var shape = new GameObject("Shape");
                    SceneManager.MoveGameObjectToScene(shape, _scene);
                    shape.transform.SetPositionAndRotation(foot, p.Rotation);
                    shape.transform.localScale = scale;
                    shape.AddComponent<MeshCollider>().sharedMesh = p.Mesh;
                    _has[p.Number] = shape;
                }
            }
            foreach (int number in _has.Keys) if (!_near.Contains(number)) _gone.Add(number);
            foreach (int number in _gone)
            {
                UnityEngine.Object.DestroyImmediate(_has[number]);
                _has.Remove(number);
            }
            _gone.Clear();
        }

        public void Dispose()
        {
            foreach (GameObject each in _has.Values) UnityEngine.Object.Destroy(each);
            _has.Clear();
            if (_scene.isLoaded) SceneManager.UnloadSceneAsync(_scene);
        }
    }
}
