using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>A buffer a viewport can show as its view, as a draw mode of Unity's scene view, e.g. the depth.</summary>
    public sealed class BufferViewportView : IViewportView
    {
        private const string IdPrefix = "buffer/";

        public BufferViewportView(BufferView buffer)
        {
            Buffer = buffer;
        }

        public BufferView Buffer { get; }

        public string Id => IdOf(Buffer);
        public string Name => BufferViewSettings.Name(Buffer);
        public string Category => ViewportViews.Buffers;
        public string Caption => Name;
        public IReadOnlyList<string> Warnings => Array.Empty<string>();

        /// <summary>A view of each buffer, in the order of <see cref="BufferView"/>.</summary>
        public static IEnumerable<IViewportView> All() => Enum.GetValues(typeof(BufferView)).Cast<BufferView>()
            .Where(buffer => buffer != BufferView.Rgb).Select(buffer => new BufferViewportView(buffer));

        /// <summary>The <see cref="Id"/> of the view of <paramref name="buffer"/>, e.g. "buffer/Depth".</summary>
        public static string IdOf(BufferView buffer) => IdPrefix + buffer;

        public IViewportViewInstance Show(ViewportSlots slots, string savedState)
        {
            var settings = string.IsNullOrEmpty(savedState)
                ? new BufferViewSettings()
                : JsonUtility.FromJson<BufferViewSettings>(savedState);
            settings.view = Buffer;
            return new BufferViewInstance(settings, slots);
        }
    }
}
