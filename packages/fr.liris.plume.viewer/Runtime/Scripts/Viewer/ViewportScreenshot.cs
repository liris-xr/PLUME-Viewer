using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Saves what a viewport shows: in PNG or JPG, its image with the overlays over the render, at the render's
    /// resolution and without the UI; in EXR, the data of its view as 32-bit floats (see <see cref="RawView"/>), with
    /// a JSON file beside it saying what they are.
    /// </summary>
    public static class ViewportScreenshot
    {
        public const string DataFormat = "exr";

        private static readonly int OpacityProperty = Shader.PropertyToID("_PlumeOpacity");
        private static readonly int CircleProperty = Shader.PropertyToID("_PlumeCircle");
        private static readonly int TargetSizeProperty = Shader.PropertyToID("_PlumeTargetSize");
        private const int LayerPass = 0;
        private const int CirclePass = 1;
        private const int JpgQuality = 95;

        private static Material _material;

        /// <summary>The name of a screenshot, without extension, e.g. "record_t12.40s_world_position".</summary>
        public static string DefaultName(string recordPath, ulong timeNanoseconds, BufferView view)
        {
            var record = string.IsNullOrEmpty(recordPath) ? "viewport" : Path.GetFileNameWithoutExtension(recordPath);
            var time = (timeNanoseconds / 1e9).ToString("0.00", CultureInfo.InvariantCulture);
            var name = BufferViewSettings.Name(view).ToLowerInvariant().Replace(' ', '_');
            return $"{record}_t{time}s_{name}";
        }

        /// <summary>
        /// Draws <paramref name="render"/> and the layers shown over it, at their opacity, then the circle of
        /// <paramref name="circle"/> if shown, as <paramref name="shown"/> shows them, and reads the image back a
        /// frame or so later, in sRGB.
        /// </summary>
        /// <param name="layers">Elements stretched over <paramref name="shown"/>, in the order drawn, each showing a
        /// render texture as its background, if displayed.</param>
        /// <param name="circle">An element of the layers drawn as a circle, by its border, or null.</param>
        public static void CaptureImage(RenderTexture render, VisualElement shown, IEnumerable<VisualElement> layers,
            VisualElement circle, Action<Texture2D> captured, Action<string> failed)
        {
            if (_material == null)
                _material = new Material(Resources.Load<Shader>("Shaders/ViewportComposite"))
                    { hideFlags = HideFlags.HideAndDontSave };

            var image = RenderTexture.GetTemporary(new RenderTextureDescriptor(render.width, render.height,
                RenderTextureFormat.ARGB32, 0) { sRGB = true });
            Graphics.Blit(render, image);

            foreach (var layer in layers)
            {
                if (layer.resolvedStyle.display == DisplayStyle.None ||
                    layer.resolvedStyle.backgroundImage.renderTexture is not { } texture)
                    continue;

                _material.SetFloat(OpacityProperty, layer.resolvedStyle.opacity);
                Graphics.Blit(texture, image, _material, LayerPass);
            }

            if (circle != null && circle.resolvedStyle.display != DisplayStyle.None &&
                circle.parent.resolvedStyle.display != DisplayStyle.None && shown.layout.width > 0)
            {
                // From the element's points to the image's pixels, from its bottom left.
                var scale = render.height / shown.layout.height;
                var rect = circle.layout;
                _material.SetVector(CircleProperty, new Vector4(rect.center.x * scale,
                    render.height - rect.center.y * scale, rect.width / 2 * scale,
                    circle.resolvedStyle.borderTopWidth * scale));
                _material.SetVector(TargetSizeProperty, new Vector4(render.width, render.height));
                // Blended over the image: the pass reads no texture.
                Graphics.Blit(Texture2D.blackTexture, image, _material, CirclePass);
            }

            AsyncGPUReadback.Request(image, 0, TextureFormat.RGBA32, request =>
            {
                RenderTexture.ReleaseTemporary(image);
                if (request.hasError)
                {
                    failed("Reading the image back from the GPU failed.");
                    return;
                }

                var texture = new Texture2D(request.width, request.height, TextureFormat.RGBA32, false);
                texture.LoadRawTextureData(request.GetData<byte>());
                captured(texture);
            });
        }

        /// <summary>Writes the image in the format of the path's extension, PNG or JPG.</summary>
        public static void WriteImage(Texture2D image, string path)
        {
            var jpg = Path.GetExtension(path).Equals(".jpg", StringComparison.OrdinalIgnoreCase);
            File.WriteAllBytes(path, jpg ? image.EncodeToJPG(JpgQuality) : image.EncodeToPNG());
        }

        /// <summary>What the JSON file beside an EXR file says of it.</summary>
        [Serializable]
        private sealed class Description
        {
            public string record;
            public string view;
            public double timeSeconds;
            public int width;
            public int height;
            public string[] channels;
            public DescribedObject[] objects;
        }

        [Serializable]
        private sealed class DescribedObject
        {
            public int id;
            public string guid;
            public string name;
            public string path;
            public string component;
        }

        /// <summary>
        /// Writes the data in an EXR file, as 32-bit floats, and beside it, in <c>path.json</c>, the record, time and
        /// view it comes from, what each channel holds, and the objects whose ids it holds, by their record GUID.
        /// </summary>
        public static void WriteData(RawView raw, string path, string recordPath, ulong timeNanoseconds,
            BufferView view)
        {
            var format = raw.Channels switch
            {
                1 => GraphicsFormat.R32_SFloat,
                2 => GraphicsFormat.R32G32_SFloat,
                3 => GraphicsFormat.R32G32B32_SFloat,
                _ => GraphicsFormat.R32G32B32A32_SFloat
            };
            File.WriteAllBytes(path, ImageConversion.EncodeArrayToEXR(raw.Pixels, format, (uint)raw.Width,
                (uint)raw.Height, 0, Texture2D.EXRFlags.OutputAsFloat));

            var description = new Description
            {
                record = recordPath,
                view = BufferViewSettings.Name(view),
                timeSeconds = timeNanoseconds / 1e9,
                width = raw.Width,
                height = raw.Height,
                channels = raw.Meaning,
                objects = raw.Objects == null ? Array.Empty<DescribedObject>() : DescribeObjects(raw)
            };
            File.WriteAllText(path + ".json", JsonUtility.ToJson(description, true));
        }

        // The objects whose ids the pixels hold, in the first channel.
        private static DescribedObject[] DescribeObjects(RawView raw)
        {
            var ids = new SortedSet<int>();
            for (var i = 0; i < raw.Pixels.Length; i += raw.Channels)
                ids.Add((int)raw.Pixels[i]);
            ids.Remove(0);

            return ids.Select(id =>
            {
                var component = raw.Objects[id - 1];
                // The replay may have destroyed it since.
                if (component == null)
                    return new DescribedObject { id = id };

                var guid = ReplayObjects.GetRecordIdentifier(component.gameObject);
                var known = ReplayObjects.Catalog.TryGet(guid, out var info);
                return new DescribedObject
                {
                    id = id,
                    guid = guid.ToString(),
                    name = known ? info.Name : component.gameObject.name,
                    path = known ? info.Path : "",
                    component = component.GetType().Name
                };
            }).ToArray();
        }
    }
}
