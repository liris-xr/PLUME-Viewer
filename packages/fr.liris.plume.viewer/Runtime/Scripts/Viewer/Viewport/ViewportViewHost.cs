using System;
using System.Collections.Generic;
using System.Linq;
using PLUME.Viewer.Visualizers;
using UnityEngine;
using UnityEngine.UIElements;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace PLUME.Viewer
{
    /// <summary>
    /// Shows one view at a time in a viewport, the viewport's render being none, and isolates the viewport from it: a
    /// view that throws is closed, its slots cleared and the viewport back to its render with a message; a view
    /// removed from <see cref="ViewportViews"/> is closed too, after its update if it is updating. Has no GPU work of
    /// its own.
    /// </summary>
    public sealed class ViewportViewHost : IDisposable
    {
        // Disposed when leaving play mode or reloading scripts, should their viewport not be: GPU resources outlive
        // the scripts that hold them.
        private static readonly HashSet<ViewportViewHost> Live = new();

        private readonly ViewportViews _views;
        private readonly VisualElement _overlay;
        private readonly Annotations _annotations;
        private readonly Action _stateChanged;
        private IViewportViewInstance _instance;

        // Inside the view's Show or Update, whose removal then waits for it to return.
        private bool _calling;
        private bool _removedWhileCalling;
        private string _removalReason;

        /// <param name="overlay">The views' UI over the render, see <see cref="ViewportSlots.Overlay"/>.</param>
        /// <param name="annotations">What the viewport shows at points of the world, see
        /// <see cref="ViewportSlots.Annotations"/>.</param>
        /// <param name="stateChanged">Saves the layout, when a view asks to.</param>
        public ViewportViewHost(ViewportViews views, VisualElement overlay, Annotations annotations,
            Action stateChanged)
        {
            _views = views;
            _overlay = overlay;
            _annotations = annotations;
            _stateChanged = stateChanged;
            Slots = new ViewportSlots(overlay, annotations, stateChanged);
            _views.Removed += OnRemoved;
            Live.Add(this);
        }

        /// <summary>The view shown, null for the render.</summary>
        public IViewportView View { get; private set; }

        /// <summary>The slots of the view shown, empty for the render.</summary>
        public ViewportSlots Slots { get; private set; }

        /// <summary>Why the view last shown was closed after it threw, null otherwise.</summary>
        public string Failure { get; private set; }

        /// <summary>Whether the view last shown was closed as it was removed.</summary>
        public bool WasRemoved { get; private set; }

        /// <summary>Why the view last shown was removed, e.g. "Generation cancelled."; null for a deletion.</summary>
        public string RemovalReason { get; private set; }

        /// <summary>Changes every time a view is shown or hidden: data read for a view is dropped once it changed.
        /// </summary>
        public int Generation { get; private set; }

        /// <summary>Raised when the host itself closed the view: it threw, or was removed.</summary>
        public event Action Closed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Live.Clear();

#if UNITY_EDITOR
        [InitializeOnLoadMethod]
        private static void DisposeOnTeardown()
        {
            AssemblyReloadEvents.beforeAssemblyReload += DisposeAll;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                    DisposeAll();
            };
        }

        private static void DisposeAll()
        {
            foreach (var host in Live.ToList())
                host.Dispose();
        }
#endif

        /// <summary>Hides the view shown and shows <paramref name="view"/>, or the render for null.</summary>
        /// <param name="savedState">The view's <see cref="SaveState"/>, or null.</param>
        public void Show(IViewportView view, string savedState)
        {
            Hide();
            Failure = null;
            WasRemoved = false;
            RemovalReason = null;
            if (view == null)
                return;

            View = view;
            IViewportViewInstance instance = null;
            Call(() => instance = view.Show(Slots, savedState), "showing");
            if (View != view)
            {
                // Failed, or removed while showing: the instance is not the host's.
                DisposeIsolated(instance);
                return;
            }

            if (instance == null)
            {
                Close(() => Failure = $"{view.Name} showed nothing and was closed.");
                return;
            }

            _instance = instance;
        }

        /// <summary>Shows the view of <paramref name="id"/> saved with a layout, or nothing when it no longer
        /// exists, e.g. a result of an earlier session.</summary>
        /// <returns>Whether the view exists.</returns>
        public bool Restore(string id, string savedState)
        {
            var view = _views.Find(id);
            Show(view, savedState);
            return view != null;
        }

        public void Update(in ViewportFrame frame)
        {
            if (_instance == null)
                return;

            // Every frame: what the update needs is passed, not captured in a closure.
            Call((Instance: _instance, Frame: frame), static state => state.Instance.Update(state.Frame),
                "updating");
        }

        /// <summary>The display settings of the view shown, null for the render or a view failing to save them.
        /// </summary>
        public string SaveState()
        {
            if (_instance == null)
                return null;

            try
            {
                return _instance.SaveState();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return null;
            }
        }

        /// <summary>Whether the view shown can export its data, see <see cref="IRawExport"/>.</summary>
        public bool HasRawExport => _instance is IRawExport;

        /// <summary>Why the view shown can't export its data now, as <see cref="IRawExport.RawUnavailability"/>;
        /// null when it can.</summary>
        public string RawUnavailability
        {
            get
            {
                if (_instance is not IRawExport export)
                    return "The view has no data to export.";

                try
                {
                    return export.RawUnavailability;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    return "The view failed to tell whether it can export its data.";
                }
            }
        }

        /// <summary>
        /// Reads the data of the view shown, as <see cref="IRawExport.ReadRaw"/>; given to <paramref name="failed"/>
        /// instead when the view has none, or was hidden before it was read.
        /// </summary>
        public void ReadRaw(Action<RawView> read, Action<string> failed)
        {
            if (_instance is not IRawExport export)
            {
                failed("The view has no data to export.");
                return;
            }

            var generation = Generation;
            bool Current() => generation == Generation;
            const string closed = "The view was closed before its data was read.";
            Call(() => export.ReadRaw(raw =>
            {
                if (Current())
                    read(raw);
                else
                    failed(closed);
            }, error => failed(Current() ? error : closed)), "exporting");

            // Closed by the call itself: it threw.
            if (!Current())
                failed(closed);
        }

        public void Dispose()
        {
            _views.Removed -= OnRemoved;
            Live.Remove(this);
            Hide();
        }

        // Calls the view, closing it if it throws; or once the call returned, if it was removed meanwhile.
        private void Call(Action call, string doing) => Call(call, static action => action(), doing);

        private void Call<T>(T state, Action<T> call, string doing)
        {
            var view = View;
            _calling = true;
            try
            {
                call(state);
            }
            catch (Exception e)
            {
                Fail(view, doing, e);
                return;
            }
            finally
            {
                _calling = false;
            }

            if (!_removedWhileCalling)
                return;

            _removedWhileCalling = false;
            CloseRemoved();
        }

        // Apart from Call, run every frame: the closure is only allocated once a view fails.
        private void Fail(IViewportView view, string doing, Exception e)
        {
            Debug.LogException(e);
            Close(() => Failure = $"{view.Name} failed while {doing} and was closed. Details in the Console.");
        }

        private void OnRemoved(IViewportView view, string why)
        {
            if (view != View)
                return;

            _removalReason = why;
            if (_calling)
                _removedWhileCalling = true;
            else
                CloseRemoved();
        }

        private void CloseRemoved() => Close(() =>
        {
            WasRemoved = true;
            RemovalReason = _removalReason;
        });

        // Hides the view as the host decided, then tells the viewport why.
        private void Close(Action why)
        {
            _removedWhileCalling = false;
            Hide();
            why();
            Closed?.Invoke();
        }

        // The view's instance first, then what it owned, then its slots: each even if the one before threw.
        private void Hide()
        {
            if (View == null)
                return;

            var instance = _instance;
            _instance = null;
            View = null;
            Generation++;
            DisposeIsolated(instance);
            Slots.Clear();
            // Fresh: a view keeping the former ones can no longer change what the viewport shows.
            Slots = new ViewportSlots(_overlay, _annotations, _stateChanged);
        }

        private static void DisposeIsolated(IDisposable disposable)
        {
            try
            {
                disposable?.Dispose();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }
    }
}
