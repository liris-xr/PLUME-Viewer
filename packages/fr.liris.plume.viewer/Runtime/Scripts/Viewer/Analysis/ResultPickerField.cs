using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.UI.Element;
using PLUME.Viewer.Pickers;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.UIElements;

#pragma warning disable CS0618 // UxmlTraits/UxmlFactory retained for Unity 2022 compatibility (UxmlElement is 2023.2+)
namespace PLUME.Viewer
{
    /// <summary>
    /// Field of a result, e.g. the one a viewport shows, by the id of its view, chosen in a
    /// <see cref="PickerWindow{T}"/> that lists the analyses' results grouped by analysis, searched by name and
    /// parameters, sorted on any column, e.g. by date. While in a panel, it lists them as they are generated, renamed
    /// and deleted.
    /// </summary>
    public sealed class ResultPickerField : BaseField<string>
    {
        [Preserve]
        public new class UxmlFactory : UxmlFactory<ResultPickerField, UxmlTraits>
        {
        }

        public new class UxmlTraits : BaseFieldTraits<string, UxmlStringAttributeDescription>
        {
        }

        private const string StyleSheetPath = "UI/Styles/picker";

        private readonly PickerBox _box;
        private readonly ViewportViews _givenViews;
        private List<AnalysisResultView> _results = new();

        // The views listed while in a panel, null while detached or without a player.
        private ViewportViews _views;

        public ResultPickerField() : this(null)
        {
        }

        /// <param name="views">The views whose results it lists; null for the player's.</param>
        public ResultPickerField(string label, ViewportViews views = null) : base(label, new VisualElement())
        {
            styleSheets.Add(Resources.Load<StyleSheet>(StyleSheetPath));
            AddToClassList("picker-field");
            _box = new PickerBox(OpenWindow, null);
            this.Q(className: inputUssClassName).Add(_box);
            _givenViews = views;
            RegisterCallback<AttachToPanelEvent>(_ => OnAttach());
            RegisterCallback<DetachFromPanelEvent>(_ => OnDetach());
            Refresh();
        }

        // The player is looked up here rather than when made: a field from UXML can be made before it exists.
        private void OnAttach()
        {
            var player = Player.Player.Instance;
            _views = _givenViews ?? (player != null ? player.Views : null);
            if (_views != null)
                _views.Changed += ListResults;
            ListResults();
        }

        private void OnDetach()
        {
            if (_views != null)
                _views.Changed -= ListResults;
            _views = null;
        }

        private void ListResults()
        {
            _results = _views == null
                ? new List<AnalysisResultView>()
                : _views.InCategory(ViewportViews.Analysis).OfType<AnalysisResultView>()
                    // A result once, by its own view, not that of each further data set.
                    .Where(view => view.ShownIndex == 0).ToList();
            Refresh();
        }

        /// <summary>The result picked, null when none is or it was deleted.</summary>
        public AnalysisResult Picked => PickedView?.Result;

        private AnalysisResultView PickedView => _results.FirstOrDefault(result => result.Id == value);

        public override void SetValueWithoutNotify(string newValue)
        {
            base.SetValueWithoutNotify(newValue);
            Refresh();
        }

        private void Refresh()
        {
            if (_box == null)
                return;

            var shown = PickedView;
            _box.Show(shown?.Name ?? "None", shown == null);
            SetEnabled(_results.Count > 0);
        }

        // Grouped by analysis, as listed in each.
        private void OpenWindow()
        {
            var search = new SearchFieldElement { Placeholder = "Search names, objects and times" };
            var filter = "";
            PickerWindow<AnalysisResultView> window = null;
            search.RegisterValueChangedCallback(evt =>
            {
                filter = evt.newValue ?? "";
                window?.Refilter();
            });

            window = PickerWindow<AnalysisResultView>.Show(panel.visualTree, new PickerRequest<AnalysisResultView>
            {
                Title = "Choose a result",
                Items = () => _results.OrderBy(result => result.Description.Analysis)
                    .Where(result => Matches(result, filter)).ToList(),
                Key = result => result.Id,
                Columns = new[]
                {
                    new PickerColumn<AnalysisResultView>
                    {
                        Title = "Name", Width = 260, Stretch = true, Text = result => result.Name,
                        SortKey = result => result.Name
                    },
                    new PickerColumn<AnalysisResultView>
                    {
                        Title = "#", Width = 36, Text = result => $"{result.Description.Number}",
                        SortKey = result => result.Description.Number
                    },
                    new PickerColumn<AnalysisResultView>
                    {
                        Title = "Analysis", Width = 130, Text = result => result.Description.Analysis,
                        Values = result => new[] { result.Description.Analysis }, OfferValues = true,
                        SortKey = result => result.Description.Analysis
                    },
                    new PickerColumn<AnalysisResultView>
                    {
                        Title = "Time range", Width = 120, Text = result => result.Description.TimeRangeText,
                        Lifespan = result => result.Description.TimeRange,
                        SortKey = result => result.Description.TimeRange.Start
                    },
                    new PickerColumn<AnalysisResultView>
                    {
                        Title = "Created", Width = 70, Text = result => result.Created.ToString("HH:mm:ss"),
                        SortKey = result => result.Created
                    },
                    new PickerColumn<AnalysisResultView>
                    {
                        Title = "Status", Width = 100, Text = Status,
                        SortKey = result => result.Result.Progress ?? 2
                    }
                },
                Tooltip = result => result.Caption,
                Duration = () => _results.Select(result => result.Description.TimeRange.End).DefaultIfEmpty().Max(),
                EmptyText = "No results. Generate one from Window ▸ Analysis.",
                Selection = new[] { value },
                Toolbar = search,
                Confirmed = picked => value = picked.FirstOrDefault()?.Id ?? value
            });
            // The results as they are added or removed, and the statuses of those generating until complete.
            var listed = _results;
            var wasGenerating = false;
            window.schedule.Execute(() =>
            {
                var generating = _results.Any(result => result.Result.Progress != null);
                if (generating || wasGenerating || listed != _results)
                    window.Refilter();
                listed = _results;
                wasGenerating = generating;
            }).Every(500);
            search.Focus();
        }

        private static string Status(AnalysisResultView result) => result.Result.Progress is { } progress
            ? $"Generating {Mathf.FloorToInt(progress * 100)} %"
            : "Complete";

        /// <summary>Whether a result's name, default name, source or time range holds every word of
        /// <paramref name="search"/>, whatever the case.</summary>
        public static bool Matches(AnalysisResultView result, string search)
        {
            var description = result.Description;
            var text = $"{result.Name} {description.DefaultName} {description.Summary}";
            return search.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .All(word => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }
}
#pragma warning restore CS0618
