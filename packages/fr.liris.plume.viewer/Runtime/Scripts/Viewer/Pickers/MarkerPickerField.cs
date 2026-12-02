using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer.Pickers
{
    /// <summary>
    /// Field of marker labels of the record, chosen in a <see cref="PickerWindow{T}"/> listing them with their
    /// occurrences. Its value is the labels, one per line.
    /// </summary>
    public class MarkerPickerField : BaseField<string>
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<MarkerPickerField, UxmlTraits>
        {
        }

        public new class UxmlTraits : BaseFieldTraits<string, UxmlStringAttributeDescription>
        {
        }

        private const string StyleSheetPath = "UI/Styles/picker";

        private readonly PickerBox _box;
        private readonly List<string> _labels = new();

        /// <summary>The chosen labels.</summary>
        public IReadOnlyList<string> Labels => _labels;

        public MarkerPickerField() : this(null)
        {
        }

        public MarkerPickerField(string label) : base(label, new VisualElement())
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("picker-field");
            _box = new PickerBox(OpenWindow, () => value = "");
            this.Q(className: inputUssClassName).Add(_box);
            RegisterCallback<AttachToPanelEvent>(_ => Refresh());
            Refresh();
        }

        public override void SetValueWithoutNotify(string newValue)
        {
            var labels = (newValue ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            base.SetValueWithoutNotify(string.Join("\n", labels));
            _labels.Clear();
            _labels.AddRange(labels);
            Refresh();
        }

        private void Refresh()
        {
            if (_box == null)
                return;

            if (_labels.Count > 0)
            {
                _box.Show(string.Join(", ", _labels), false, string.Join("\n", _labels));
                return;
            }

            var hasMarkers = ReplayObjects.IsAvailable && RecordMarkers.For(ReplayObjects.Record).Count > 0;
            _box.Show(!ReplayObjects.IsAvailable || hasMarkers ? "None" : "None (the record has no markers)", true);
        }

        private void OpenWindow()
        {
            if (!ReplayObjects.IsAvailable)
                return;

            var record = ReplayObjects.Record;
            PickerWindow<RecordMarker>.Show(panel.visualTree, new PickerRequest<RecordMarker>
            {
                Title = (label ?? "Markers").TrimEnd(':', ' '),
                Multiple = true,
                Items = () => RecordMarkers.For(record),
                Key = marker => marker.Label,
                Columns = new[]
                {
                    new PickerColumn<RecordMarker>
                    {
                        Title = "Label", Width = 220, Text = marker => marker.Label,
                        Values = marker => new[] { marker.Label }, OfferValues = true, SortKey = marker => marker.Label
                    },
                    new PickerColumn<RecordMarker>
                    {
                        Title = "Occurrences", Width = 90, Text = marker => marker.Count.ToString(),
                        SortKey = marker => marker.Count
                    },
                    new PickerColumn<RecordMarker>
                    {
                        Title = "First – last", Width = 140,
                        Text = marker => $"{ObjectPickerWindow.FormatTime(marker.FirstTime)} – " +
                                         ObjectPickerWindow.FormatTime(marker.LastTime),
                        Lifespan = marker => (marker.FirstTime, marker.LastTime),
                        SortKey = marker => marker.FirstTime
                    }
                },
                Tooltip = marker => $"{marker.Label}: {marker.Count} occurrences",
                Duration = () => record.Duration,
                EmptyText = "The record has no markers",
                Selection = _labels,
                Confirmed = picked => value = string.Join("\n", picked.Select(marker => marker.Label))
            });
        }
    }
}
#pragma warning restore CS0618
