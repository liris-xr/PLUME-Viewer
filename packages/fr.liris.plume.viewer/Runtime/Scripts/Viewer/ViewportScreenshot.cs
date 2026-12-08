using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Cysharp.Threading.Tasks;
using PLUME.Viewer.Pickers;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// Saves what a viewport shows: in PNG or JPG, its image with the layers over the render (see
    /// <see cref="ViewportLayers"/>), at the render's resolution and without the UI; in EXR, the data of its view as
    /// 32-bit floats (see <see cref="RawView"/>), with a JSON file beside it saying what they are.
    /// </summary>
    public static class ViewportScreenshot
    {
        public const string DataFormat = "exr";

        private static readonly int OpacityProperty = Shader.PropertyToID("_PlumeOpacity");
        private static readonly int CircleProperty = Shader.PropertyToID("_PlumeCircle");
        private static readonly int TargetSizeProperty = Shader.PropertyToID("_PlumeTargetSize");
        private const int LayerPass = 0;
        private const int CirclePass = 1;
        private const int GeometryPass = 3;
        private const int JpgQuality = 95;

        // The labels' style, in points, as an image of CaptionReferenceHeight pixels shows it.
        private const float CaptionReferenceHeight = 540;
        private const float MaxCaptionScale = 4;

        private static Material _material;

        private static Material CompositeMaterial => _material != null
            ? _material
            : _material = new Material(Resources.Load<Shader>("Shaders/ViewportComposite"))
                { hideFlags = HideFlags.HideAndDontSave };

        /// <summary>
        /// Saves a screenshot of the viewport where the user chooses: the image of its <paramref name="layers"/> and
        /// the view's data are read at once, the replay may move meanwhile, and the one asked for is saved once its
        /// path is chosen. EXR is offered while the view's data can be read.
        /// </summary>
        /// <param name="dialogRoot">The element the file dialog opens over.</param>
        /// <param name="viewName">What the viewport shows, e.g. "World Position" or a result's name.</param>
        /// <param name="warnings">The warnings of the result shown, empty for none.</param>
        /// <param name="rawUnavailability">Why the view's data can't be read, null when it can.</param>
        /// <param name="readRaw">Reads the view's data, as <see cref="IRawExport.ReadRaw"/>.</param>
        public static void Take(ViewportLayers layers, VisualElement dialogRoot, string recordPath,
            ulong timeNanoseconds, string viewName, string[] warnings, string rawUnavailability,
            Action<Action<RawView>, Action<string>> readRaw)
        {
            var canvas = new GpuCanvas();
            layers.Compose(canvas);
            var image = canvas.Read();

            var raw = new UniTaskCompletionSource<(RawView, string)>();
            if (rawUnavailability == null)
                readRaw(read => raw.TrySetResult((read, null)), error => raw.TrySetResult((null, error)));
            else
                raw.TrySetResult((null, rawUnavailability));

            var path = new UniTaskCompletionSource<string>();
            var formats = rawUnavailability == null ? new[] { "png", "jpg", DataFormat } : new[] { "png", "jpg" };
            FileDialog.Save(dialogRoot, "Save screenshot", DefaultName(recordPath, timeNanoseconds, viewName), formats,
                chosen => path.TrySetResult(chosen), () => path.TrySetResult(null));

            Save(image, raw.Task, path.Task,
                (data, chosen) => WriteData(data, chosen, recordPath, timeNanoseconds, viewName, warnings),
                captured => CoreUtils.Destroy(captured)).Forget();
        }

        /// <summary>
        /// Saves the image, or the data for an EXR path, once read; nothing once the dialog was cancelled, its path
        /// null. Frees the image once, whatever happens.
        /// </summary>
        internal static async UniTask Save(UniTask<(Texture2D Image, string Error)> image,
            UniTask<(RawView Raw, string Error)> raw, UniTask<string> path, Action<RawView, string> writeData,
            Action<Texture2D> free)
        {
            var chosen = await path;
            var (captured, imageError) = await image;
            try
            {
                if (chosen == null)
                    return;

                if (Path.GetExtension(chosen).Equals("." + DataFormat, StringComparison.OrdinalIgnoreCase))
                {
                    var (data, rawError) = await raw;
                    writeData(data ?? throw new IOException(rawError), chosen);
                }
                else
                    WriteImage(captured != null ? captured : throw new IOException(imageError), chosen);

                Debug.Log($"Saved the screenshot of the viewport to {chosen}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"The screenshot of the viewport can't be saved to {chosen}: {e.Message}");
            }
            finally
            {
                if (captured != null)
                    free(captured);
            }
        }

        /// <summary>The name of a screenshot, without extension, e.g. "record_t12.40s_world_position".</summary>
        /// <param name="viewName">What the viewport shows, e.g. "World Position" or a result's name.</param>
        public static string DefaultName(string recordPath, ulong timeNanoseconds, string viewName)
        {
            var record = string.IsNullOrEmpty(recordPath) ? "viewport" : Path.GetFileNameWithoutExtension(recordPath);
            var time = (timeNanoseconds / 1e9).ToString("0.00", CultureInfo.InvariantCulture);
            return $"{record}_t{time}s_{FileDialog.SafeName(viewName, "view").ToLowerInvariant()}";
        }

        /// <summary>
        /// The scale of the labels, the caption among them, from their points to the image's pixels: by the image's
        /// height only, so that they take the same share of an image of any aspect ratio, e.g. of a narrow viewport's;
        /// within readable bounds.
        /// </summary>
        internal static float CaptionScale(int imageHeight) =>
            Mathf.Clamp(imageHeight / CaptionReferenceHeight, 1, MaxCaptionScale);

        // Draws on the GPU into an image of the render's size, in sRGB, read back a frame or so later.
        private sealed class GpuCanvas : IScreenshotCanvas
        {
            private RenderTexture _image;

            public void Copy(Texture render)
            {
                _image = RenderTexture.GetTemporary(new RenderTextureDescriptor(render.width, render.height,
                    RenderTextureFormat.ARGB32, 0) { sRGB = true });
                Graphics.Blit(render, _image);
            }

            public void Draw(Texture layer)
            {
                if (layer == null)
                    return;

                CompositeMaterial.SetFloat(OpacityProperty, 1);
                Graphics.Blit(layer, _image, CompositeMaterial, LayerPass);
            }

            public void DrawRing(Rect bounds, float width)
            {
                // In the image's pixels, from its bottom left.
                CompositeMaterial.SetVector(CircleProperty, new Vector4(bounds.center.x * _image.width,
                    (1 - bounds.center.y) * _image.height, bounds.height / 2 * _image.height, width * _image.height));
                CompositeMaterial.SetVector(TargetSizeProperty, new Vector4(_image.width, _image.height));
                // Blended over the image: the pass reads no texture.
                Graphics.Blit(Texture2D.blackTexture, _image, CompositeMaterial, CirclePass);
            }

            // In the label's style, scaled from points to the image's pixels; cut short with an ellipsis to fit.
            public void DrawLabel(Label label, Vector2 pin, Vector2 pivot)
            {
                var style = label.resolvedStyle;
                var scale = CaptionScale(_image.height);
                var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                var size = Mathf.Max(1, Mathf.RoundToInt(style.fontSize * scale));
                var padding = scale *
                              new Vector4(style.paddingLeft, style.paddingTop, style.paddingRight, style.paddingBottom);
                var margin = scale *
                             new Vector4(style.marginLeft, style.marginTop, style.marginRight, style.marginBottom);
                var text = Fit(font, label.text, size, _image.width - margin.x - margin.z - padding.x - padding.z);
                // Requested last: requesting characters may move those requested before in the font's texture.
                font.RequestCharactersInTexture(text + "Hg", size);
                font.GetCharacterInfo('H', out var ascender, size);
                font.GetCharacterInfo('g', out var descender, size);
                var boxSize = new Vector2(Advance(font, text, size) + padding.x + padding.z,
                    ascender.maxY - descender.minY + padding.y + padding.w);
                // The box's pivot at the pin, kept off it by the margins on that side.
                var offset = new Vector2(Mathf.Lerp(margin.x, -margin.z, pivot.x),
                    Mathf.Lerp(margin.y, -margin.w, pivot.y));
                var box = new Rect(Vector2.Scale(pin, new Vector2(_image.width, _image.height)) + offset -
                                   Vector2.Scale(pivot, boxSize), boxSize);

                DrawQuads(Texture2D.whiteTexture, () =>
                {
                    GL.Color(Shown(style.backgroundColor, style.opacity));
                    GL.Vertex3(box.xMin, box.yMin, 0);
                    GL.Vertex3(box.xMax, box.yMin, 0);
                    GL.Vertex3(box.xMax, box.yMax, 0);
                    GL.Vertex3(box.xMin, box.yMax, 0);
                });

                var baseline = box.yMin + padding.y + ascender.maxY;
                DrawQuads(font.material.mainTexture, () =>
                {
                    GL.Color(Shown(style.color, style.opacity));
                    var x = box.xMin + padding.x;
                    foreach (var character in text)
                    {
                        if (!font.GetCharacterInfo(character, out var glyph, size))
                            continue;

                        GL.TexCoord2(glyph.uvTopLeft.x, glyph.uvTopLeft.y);
                        GL.Vertex3(x + glyph.minX, baseline - glyph.maxY, 0);
                        GL.TexCoord2(glyph.uvTopRight.x, glyph.uvTopRight.y);
                        GL.Vertex3(x + glyph.maxX, baseline - glyph.maxY, 0);
                        GL.TexCoord2(glyph.uvBottomRight.x, glyph.uvBottomRight.y);
                        GL.Vertex3(x + glyph.maxX, baseline - glyph.minY, 0);
                        GL.TexCoord2(glyph.uvBottomLeft.x, glyph.uvBottomLeft.y);
                        GL.Vertex3(x + glyph.minX, baseline - glyph.minY, 0);
                        x += glyph.advance;
                    }
                });
            }

            public void Fill(Color color)
            {
                DrawQuads(Texture2D.whiteTexture, () =>
                {
                    GL.Color(Shown(color, 1));
                    GL.Vertex3(0, 0, 0);
                    GL.Vertex3(_image.width, 0, 0);
                    GL.Vertex3(_image.width, _image.height, 0);
                    GL.Vertex3(0, _image.height, 0);
                });
            }

            /// <summary>The image, in sRGB, or why it can't be read.</summary>
            public UniTask<(Texture2D Image, string Error)> Read()
            {
                var image = _image;
                var read = new UniTaskCompletionSource<(Texture2D, string)>();
                AsyncGPUReadback.Request(image, 0, TextureFormat.RGBA32, request =>
                {
                    RenderTexture.ReleaseTemporary(image);
                    if (request.hasError)
                    {
                        read.TrySetResult((null, "Reading the image back from the GPU failed."));
                        return;
                    }

                    var texture = new Texture2D(request.width, request.height, TextureFormat.RGBA32, false);
                    texture.LoadRawTextureData(request.GetData<byte>());
                    read.TrySetResult((texture, null));
                });
                return read.Task;
            }

            // Quads in pixels from the image's top left, as the UI's, in their vertex colors at the alpha of the
            // texture.
            private void DrawQuads(Texture texture, Action quads)
            {
                var active = RenderTexture.active;
                RenderTexture.active = _image;
                GL.PushMatrix();
                GL.LoadPixelMatrix(0, _image.width, _image.height, 0);
                CompositeMaterial.mainTexture = texture;
                CompositeMaterial.SetPass(GeometryPass);
                GL.Begin(GL.QUADS);
                quads();
                GL.End();
                GL.PopMatrix();
                RenderTexture.active = active;
                CompositeMaterial.mainTexture = null;
            }

            // A UI color at that opacity, written to an image encoded as sRGB, which a UI color already is.
            private static Color Shown(Color color, float opacity)
            {
                color.a *= opacity;
                return QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
            }
        }

        // The text, or its start followed by an ellipsis, in at most that width.
        private static string Fit(Font font, string text, int size, float width)
        {
            font.RequestCharactersInTexture(text + "…", size);
            if (Advance(font, text, size) <= width)
                return text;

            for (var length = text.Length - 1; length > 0; length--)
            {
                var cut = text[..length].TrimEnd() + "…";
                if (Advance(font, cut, size) <= width)
                    return cut;
            }

            return "…";
        }

        private static float Advance(Font font, string text, int size) =>
            text.Sum(character => font.GetCharacterInfo(character, out var glyph, size) ? glyph.advance : 0);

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
            public string[] warnings;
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
        /// view it comes from, what each channel holds, the objects whose ids it holds, by their record GUID, and the
        /// warnings of the result it shows, if any.
        /// </summary>
        /// <param name="viewName">What the viewport shows, e.g. "World Position".</param>
        /// <param name="warnings">The <see cref="Analysis.AnalysisModuleResult.Warnings"/> of the result shown, empty
        /// for none.</param>
        public static void WriteData(RawView raw, string path, string recordPath, ulong timeNanoseconds,
            string viewName, string[] warnings)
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
                view = viewName,
                timeSeconds = timeNanoseconds / 1e9,
                width = raw.Width,
                height = raw.Height,
                channels = raw.Meaning,
                objects = raw.Objects == null ? Array.Empty<DescribedObject>() : DescribeObjects(raw),
                warnings = warnings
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
