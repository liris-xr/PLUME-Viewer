using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Visualizers
{
    /// <summary>
    /// A live display of the record at the player's current time, following play and seek, drawn in every preview.
    /// Unlike an analysis, it generates nothing: it is enabled or not, with its settings.
    /// </summary>
    public abstract class Visualizer : MonoBehaviour
    {
        public Player.Player player;

        [NonSerialized] public bool isEnabled;
    }

    /// <summary>The settings of a <see cref="Visualizer"/>, in a foldout of the Visualizers panel.</summary>
    public abstract class VisualizerUI<T> : MonoBehaviour where T : Visualizer
    {
        public T module;

        public MainWindowUI mainWindowUI;

        /// <summary>Wraps the settings in a foldout titled with <see cref="GetTitle"/>.</summary>
        public VisualTreeAsset containerTemplate;

        public VisualTreeAsset optionsTemplate;

        protected VisualElement Container;
        protected VisualElement Options;

        protected void Awake()
        {
            Container = containerTemplate.Instantiate();
            Options = optionsTemplate.Instantiate();
            Container.Q<Toggle>().Q<Label>().text = GetTitle();
            Container.Q<VisualElement>("options-container").Add(Options);

            // The container is shared with the analyses, which list their results under their settings.
            Container.Q<Foldout>("results-foldout").style.display = DisplayStyle.None;
            Container.Q<Label>("no-results-label").style.display = DisplayStyle.None;
        }

        protected void Start()
        {
            mainWindowUI.VisualizersContainer.Q("visualizers").Add(Container);
        }

        public abstract string GetTitle();
    }
}
