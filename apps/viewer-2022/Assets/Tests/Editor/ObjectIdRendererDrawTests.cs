using System.Linq;
using NUnit.Framework;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.UI;

namespace PLUME.Tests
{
    // Where ObjectIdRenderer draws renderers, compared with where Unity puts them.
    public class ObjectIdRendererDrawTests
    {
        private const int Size = 128;

        // The pixels of the renderer's id, drawn from 5 m in front of the point, 6 m wide.
        private static bool[] Ids(Renderer r, Vector3 at)
        {
            var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.Translate(at + new Vector3(0, 0, -5)).inverse;
            var target = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(Size, Size, RenderTextureFormat.ARGB32, 24) { sRGB = false });
            ObjectIdRenderer.Draw(target, view, Matrix4x4.Ortho(-3, 3, -3, 3, 0.01f, 100), new Component[] { r },
                _ => ObjectIdRenderer.EncodeId(1), ObjectIdRenderer.IdMaterial, 0);

            var readback = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true);
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            var ids = readback.GetPixels32().Select(pixel => ObjectIdRenderer.DecodeId(pixel) == 1).ToArray();
            Object.DestroyImmediate(readback);
            return ids;
        }

        // Whether the renderer's id is at the point of the world, drawn as by Ids from in front of the origin.
        private static bool IdAt(Renderer r, Vector3 point)
        {
            var pixel = Vector2Int.FloorToInt(((Vector2)point + new Vector2(3, 3)) / 6 * Size);
            return Ids(r, Vector3.zero)[pixel.y * Size + pixel.x];
        }

        [Test]
        public void AWorldSpaceLine_IsDrawnAtItsPositions()
        {
            // Unity builds a line's geometry in the world, wherever its transform is.
            var line = new GameObject("Line").AddComponent<LineRenderer>();
            line.transform.position = Vector3.right;
            line.alignment = LineAlignment.TransformZ;
            line.widthMultiplier = 0.2f;
            line.SetPositions(new[] { new Vector3(-1, -1, 0), new Vector3(-1, 1, 0) });

            try
            {
                Assert.That(IdAt(line, Vector3.left), Is.True);
                Assert.That(IdAt(line, Vector3.zero), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(line.gameObject);
            }
        }

        // As the canvas draws them now, whatever it drew last: Unity updates their depth once per viewer frame only, when a
        // generation may replay many frames.
        [Test]
        public void CoplanarGraphics_AreDrawnInTheirHierarchysOrder_AsItIsNow()
        {
            var canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            Image Panel(string name)
            {
                var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                image.transform.SetParent(canvas.transform, false);
                image.rectTransform.sizeDelta = Vector2.one;
                return image;
            }

            var first = Panel("First");
            var second = Panel("Second");
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.transform.position = new Vector3(0, 0, -5);
            try
            {
                Canvas.ForceUpdateCanvases();
                var drawn = new Component[] { first, second };
                Assert.That(ObjectIdRenderer.Pick(camera, new Vector2(0.5f, 0.5f), drawn), Is.SameAs(second));
                second.transform.SetAsFirstSibling();
                Assert.That(ObjectIdRenderer.Pick(camera, new Vector2(0.5f, 0.5f), drawn), Is.SameAs(first));
            }
            finally
            {
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(canvas.gameObject);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AScaledSkinnedMesh_IsDrawnWhereUnitySkinsIt(bool rootBone)
        {
            // A cube skinned to a bone, under a parent scaled unevenly, its root bone scaled too.
            var parent = new GameObject("Parent").transform;
            parent.SetPositionAndRotation(new Vector3(1, 2, 3), Quaternion.Euler(10, 20, 30));
            parent.localScale = new Vector3(2, 1, 0.5f);
            var skin = new GameObject("Skin").transform;
            skin.SetParent(parent, false);
            skin.localRotation = Quaternion.Euler(0, 45, 0);
            skin.localScale = new Vector3(1.5f, 0.8f, 1.2f);
            var bone = new GameObject("Bone").transform;
            bone.SetParent(parent, false);
            bone.localPosition = Vector3.up;
            var root = new GameObject("Root bone").transform;
            root.SetParent(parent, false);
            root.localRotation = Quaternion.Euler(30, 0, 0);
            root.localScale = new Vector3(3, 1, 1);

            var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var mesh = new Mesh
            {
                vertices = cube.vertices, triangles = cube.triangles,
                boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1 }, cube.vertexCount).ToArray(),
                bindposes = new[] { bone.worldToLocalMatrix * skin.localToWorldMatrix }
            };
            var skinned = skin.gameObject.AddComponent<SkinnedMeshRenderer>();
            skinned.bones = new[] { bone };
            skinned.rootBone = rootBone ? root : null;
            skinned.sharedMesh = mesh;
            skinned.forceMatrixRecalculationPerRender = true;
            bone.localRotation = Quaternion.Euler(20, 0, 30);

            // Unity's snapshot of the pose, in the skinned renderer's space, at its place.
            var baked = new Mesh();
            skinned.BakeMesh(baked, true);
            var snapshot = new GameObject("Snapshot").transform;
            snapshot.SetParent(parent, false);
            snapshot.localRotation = skin.localRotation;
            snapshot.localScale = skin.localScale;
            snapshot.gameObject.AddComponent<MeshFilter>().sharedMesh = baked;
            var snapshotRenderer = snapshot.gameObject.AddComponent<MeshRenderer>();

            try
            {
                var at = snapshotRenderer.bounds.center;
                var expected = Ids(snapshotRenderer, at);

                Assert.That(expected.Count(id => id), Is.GreaterThan(100));
                Assert.That(Ids(skinned, at), Is.EqualTo(expected));
            }
            finally
            {
                Object.DestroyImmediate(parent.gameObject);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(baked);
            }
        }
    }
}
