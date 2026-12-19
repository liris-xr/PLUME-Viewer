using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer
{
    /// <summary>
    /// A live display of the record at the replay's current frame, drawn in every viewport as a layer: a plain class the
    /// viewer finds (every public one of the assemblies loaded, the viewer's and its addons', see
    /// <see cref="VisualizerHost"/>), gives a foldout in the Visualizers panel, turned on there, and calls. Only the
    /// viewer calls it, always inside try/catch: an exception turns it off with its message, nothing else.
    /// </summary>
    public abstract class Visualizer
    {
        // Under it, the objects of CreateObject, made at the first.
        private GameObject _objects;

        /// <summary>Its name, that of its foldout.</summary>
        public abstract string Title { get; }

        /// <summary>Its place in the Visualizers panel and in the viewports' stack of layers, lowest first (at the
        /// bottom), then by title.</summary>
        protected internal virtual int Order => int.MaxValue;

        /// <summary>What it draws, kept until the next <see cref="OnReplayUpdate"/>, which starts it empty.</summary>
        protected internal Drawing Draw { get; } = new();

        /// <summary>What it tells under its options, e.g. what the gaze looks at or why none is shown; null for
        /// nothing. Read every fixed frame.</summary>
        protected internal virtual string Status => null;

        /// <summary>The record loaded, null while none is.</summary>
        protected internal Record Record { get; internal set; }

        /// <summary>Its options, made from its parameters' public fields; null for none.</summary>
        internal virtual AnalysisParameters Options => null;

        /// <summary>Gives a visualizer of data what it draws (see <see cref="Visualizer{TParameters,TData}"/>).
        /// </summary>
        /// <exception cref="System.InvalidOperationException">It draws no data.</exception>
        internal virtual void Bind(object data) =>
            throw new System.InvalidOperationException($"{GetType().Name} draws no data.");

        /// <summary>Once it is turned on, the record loaded and its options bound, before its first update.</summary>
        protected internal virtual void OnStart()
        {
        }

        /// <summary>
        /// Draws the replay's <paramref name="frame"/>, valid during this call only: called when the current frame or
        /// its options change. <see cref="Draw"/> is empty at the call; an object hidden from the viewports
        /// (<see cref="Frame.HideInViewports{T}"/>) stays hidden while each update hides it.
        /// </summary>
        protected internal virtual void OnReplayUpdate(Frame frame)
        {
        }

        /// <summary>Once it is turned off, fails, the record is closed or the viewer quits: releases what it made.
        /// The objects of <see cref="CreateObject"/> are destroyed after it.</summary>
        protected internal virtual void OnStop()
        {
        }

        /// <summary>Sets up what its options' fields can't do alone, once the panel is made, e.g. fields shared with
        /// an analysis, or a control of its own placed by its layout: each field is named after its parameter.</summary>
        protected internal virtual void SetUpOptions(VisualElement options)
        {
        }

        /// <summary>Updates its options every fixed frame once the record is loaded, e.g. the parameters a control of
        /// its own sets.</summary>
        protected internal virtual void RefreshOptions()
        {
        }

        /// <summary>
        /// A GameObject of its own, e.g. a modelled arrow or a controller model, a copy of <paramref name="prefab"/> or
        /// empty: drawn into its layer's image only, never by the replay's cameras, its pose set in
        /// <see cref="OnReplayUpdate"/>; destroyed once it stops. For a few rich objects; <see cref="Draw"/> for data.
        /// </summary>
        protected GameObject CreateObject(string name, GameObject prefab = null)
        {
            if (_objects == null)
                _objects = new GameObject($"{Title} (visualizer)");

            var created = prefab != null ? Object.Instantiate(prefab, _objects.transform) : new GameObject();
            created.name = name;
            created.transform.SetParent(_objects.transform, false);
            return created;
        }

        /// <summary>Its objects' renderers drawn into its layer (see <see cref="CreateObject"/>), made unseen by the
        /// cameras.</summary>
        internal IEnumerable<MeshRenderer> ObjectRenderers()
        {
            if (_objects == null)
                yield break;

            foreach (var r in _objects.GetComponentsInChildren<MeshRenderer>())
            {
                r.forceRenderingOff = true;
                yield return r;
            }
        }

        /// <summary>Destroys the objects of <see cref="CreateObject"/>.</summary>
        internal void DestroyObjects()
        {
            if (_objects != null)
                Object.Destroy(_objects);
            _objects = null;
        }
    }

    /// <summary>
    /// A <see cref="Visualizer"/> with options: the public fields of its <typeparamref name="TParameters"/>, shown and
    /// validated as an analysis' parameters (see <see cref="AnalysisParameters"/>), its foldout built from them.
    /// </summary>
    public abstract class Visualizer<TParameters> : Visualizer where TParameters : AnalysisParameters, new()
    {
        /// <summary>The values its foldout's fields are set to.</summary>
        public TParameters Parameters { get; } = new();

        internal override AnalysisParameters Options => Parameters;
    }

    /// <summary>
    /// A <see cref="Visualizer{TParameters}"/> of data: of a result or of one of its data sets, e.g. a
    /// <see cref="PathOverTime"/>, drawn with the replay's frames, e.g. "looked at for 3.2 s" looked up by
    /// <see cref="Frame.Time"/>. It is reached through the result: the card of every result of
    /// <typeparamref name="TData"/>, or holding a data set of it, offers it in its Visualize menu, which opens one for
    /// that data in the Visualizers panel, turned on, under its title and the data's name; it closes once the result
    /// is deleted. It never has a foldout of its own otherwise.
    /// </summary>
    /// <typeparam name="TData">The result or data set type it draws.</typeparam>
    public abstract class Visualizer<TParameters, TData> : Visualizer<TParameters>
        where TParameters : AnalysisParameters, new() where TData : class
    {
        /// <summary>What it draws, set before <see cref="Visualizer.OnStart"/>; read-only, as results are once
        /// generated.</summary>
        public TData Data { get; internal set; }

        internal override void Bind(object data) => Data = (TData)data;
    }
}
