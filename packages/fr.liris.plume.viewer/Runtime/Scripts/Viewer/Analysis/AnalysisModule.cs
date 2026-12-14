using System;
using System.Collections;
using System.Collections.Generic;
using PLUME.UI.Element;
using PLUME.Viewer.Player;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    public abstract class AnalysisModule : MonoBehaviour
    {
        /// <summary>Whether the last generation finished, rather than being cancelled or failing.</summary>
        public bool LastGenerationCompleted { get; protected set; }

        /// <summary>Why the last generation did not finish, for the user, with how serious it is, or null.</summary>
        public (string Text, HelpBoxMessageType Type)? GenerationMessage { get; protected set; }

        /// <summary>Forgets <see cref="GenerationMessage"/>, e.g. once the inputs changed.</summary>
        public void ClearGenerationMessage()
        {
            GenerationMessage = null;
        }
    }

    public abstract class AnalysisModuleWithResults<T> : AnalysisModule where T : AnalysisModuleResult
    {
        public Player.Player player;

        private Coroutine _generation;

        // Why the generation running did not finish, or null.
        private (string Text, HelpBoxMessageType Type)? _failure;

        /// <summary>Whether a result is being generated, over several frames.</summary>
        public bool IsGenerating { get; private set; }

        private float _generationProgress;

        public float GenerationProgress
        {
            get => _generationProgress;
            protected set
            {
                _generationProgress = value;
                if (GeneratingResult != null)
                    GeneratingResult.Progress = value;
            }
        }

        /// <summary>The result being generated, shown as it fills; null while none is.</summary>
        public T GeneratingResult { get; private set; }

        /// <summary>The replay the generation running opened with <see cref="OpenReplay"/>, null while none is.
        /// </summary>
        protected Replay GenerationReplay { get; private set; }

        /// <summary>Raised once a generation started filling <see cref="GeneratingResult"/>, and once it ended: the
        /// result is then added to its <see cref="AnalysisResults{T}"/> if it completed (see
        /// <see cref="AnalysisModule.LastGenerationCompleted"/>), else discarded right after.</summary>
        public event Action GeneratingResultChanged;

        /// <summary>A time range for the user, e.g. "between 0:00:01.000 and 0:00:05.000".</summary>
        protected static string Between(ulong startTime, ulong endTime) =>
            $"between {TimeFieldElement.Format(startTime, true)} and {TimeFieldElement.Format(endTime, true)}";

        /// <summary>Starts a generation of the module, e.g. its GenerateHeatmap: see <see cref="RunGeneration"/>.
        /// </summary>
        public void Generate(IEnumerator generation)
        {
            if (player.GetModuleGenerating() != null)
            {
                GenerationMessage = ("Another analysis is generating. Wait for it or cancel it.",
                    HelpBoxMessageType.Info);
                return;
            }

            _generation = StartCoroutine(RunGeneration(generation));
        }

        /// <summary>Stops the generation: the viewer is left as it was before it.</summary>
        public void CancelGeneration()
        {
            if (!IsGenerating)
                return;

            if (_generation != null)
                StopCoroutine(_generation);

            _failure = ("Generation cancelled. Earlier results are unchanged.", HelpBoxMessageType.Info);
            EndGeneration(false);
        }

        /// <summary>
        /// Shows <paramref name="result"/> while the generation running fills it, as <see cref="GeneratingResult"/>:
        /// it is among the results once the generation completes, else it is discarded.
        /// </summary>
        protected void BeginResult(T result)
        {
            GeneratingResult = result;
            result.Progress = GenerationProgress;
            GeneratingResultChanged?.Invoke();
        }

        /// <summary>
        /// Opens <see cref="GenerationReplay"/>, a replay of the record of its own for the generation running: it is
        /// disposed once the generation ends, however it ends, which hands the scene back to the main replay.
        /// </summary>
        protected void OpenReplay(Record record, RecordAssetBundle assets)
        {
            GenerationReplay = new Replay(record, assets, player.playerModulesRoot, false);
        }

        /// <summary>
        /// Ends the generation running without a result, for a reason the user can act on (e.g. no gaze samples):
        /// the generation then stops with <c>yield break</c>, and the message is shown in the module's panel.
        /// </summary>
        protected void FailGeneration(string message)
        {
            _failure = (message, HelpBoxMessageType.Error);
        }

        /// <summary>
        /// Runs a generation, however it ends: finished, failed with <see cref="FailGeneration"/>, cancelled, or
        /// failed with an unexpected exception, reported once as a warning. <see cref="OnGenerationEnded"/> then
        /// releases what it holds, once, and the generating state is left. The enumerators it yields are run here too,
        /// for their exceptions to end it the same way.
        /// </summary>
        internal IEnumerator RunGeneration(IEnumerator generation)
        {
            IsGenerating = true;
            GenerationProgress = 0;
            LastGenerationCompleted = false;
            GenerationMessage = null;
            _failure = null;

            if (player != null)
                player.SetModuleGenerating(this);

            var enumerators = new Stack<IEnumerator>();
            enumerators.Push(generation);

            while (enumerators.Count > 0)
            {
                object current;

                try
                {
                    if (!enumerators.Peek().MoveNext())
                    {
                        enumerators.Pop();
                        continue;
                    }

                    current = enumerators.Peek().Current;
                }
                catch (Exception e)
                {
                    // A bug: reported for it to be fixed, while the viewer goes on as before the generation.
                    Debug.LogWarning($"{GetType().Name}: the generation failed (internal error) and was cancelled." +
                                     $"\n{e}");
                    _failure = ("Generation failed because of an internal error. Details are in the log.",
                        HelpBoxMessageType.Error);
                    EndGeneration(false);
                    yield break;
                }

                if (current is IEnumerator nested)
                    enumerators.Push(nested);
                else
                    yield return current;
            }

            EndGeneration(_failure == null);
        }

        // Once per generation, whichever way it ended.
        private void EndGeneration(bool completed)
        {
            if (!IsGenerating)
                return;

            _generation = null;

            try
            {
                GenerationReplay?.Dispose();
                OnGenerationEnded(completed);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{GetType().Name}: releasing the generation failed (internal error).\n{e}");
            }

            GenerationReplay = null;
            IsGenerating = false;
            LastGenerationCompleted = completed;
            GenerationMessage = completed ? null : _failure;
            EndResult(completed);

            if (player != null && player.GetModuleGenerating() == this)
                player.SetModuleGenerating(null);
        }

        // The result generated is complete, or hidden by the viewports showing it before it is released.
        private void EndResult(bool completed)
        {
            var result = GeneratingResult;
            if (result == null)
                return;

            GeneratingResult = null;
            result.Progress = null;
            try
            {
                GeneratingResultChanged?.Invoke();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (!completed)
                (result as IDisposable)?.Dispose();
        }

        /// <summary>
        /// Releases what a generation holds (its buffers, and the result it did not hand over), once it ended and its
        /// replay is disposed: <paramref name="completed"/> is false when it was cancelled or failed.
        /// </summary>
        protected virtual void OnGenerationEnded(bool completed)
        {
        }

        // E.g. the record unloaded or play mode stopped during a generation.
        protected virtual void OnDestroy()
        {
            CancelGeneration();
        }
    }

    /// <summary>
    /// An analysis of the viewer, declared in one place: its <see cref="Title"/>, its options, the parameters read from
    /// them, its generation and the card of its results. The viewer does the rest: it finds every public one in the
    /// assemblies loaded, the viewer's and its addons' (see <see cref="Analyses"/>), creates it once the main window
    /// opens and gives it a panel kind, a Window menu entry, and a panel with its options, the time range, Generate,
    /// the progress and Cancel, then its results.
    /// </summary>
    /// <typeparam name="TResult">The results it generates.</typeparam>
    /// <typeparam name="TParameters">The parameters of a generation, read from its options.</typeparam>
    public abstract class AnalysisModule<TResult, TParameters> : AnalysisModuleWithResults<TResult>, IPanelAnalysis
        where TResult : AnalysisModuleResult where TParameters : IAnalysisParameters
    {
        /// <summary>Its name, that of its panel and of its Window menu entry, which saved layouts know it by.</summary>
        public abstract string Title { get; }

        /// <summary>Resources path of its options, a UXML of its own fields only: its panel shows them above the time
        /// range and Generate.</summary>
        protected internal abstract string OptionsPath { get; }

        /// <summary>Finds its fields in <paramref name="options"/> and sets their defaults, once the record is loaded.
        /// </summary>
        protected internal abstract void SetUpOptions(VisualElement options);

        /// <summary>The parameters its options are set to, over this time range of the record, in nanoseconds.
        /// </summary>
        protected internal abstract TParameters ReadParameters(ulong startTime, ulong endTime);

        /// <summary>The generation of a result with these parameters, e.g. the module's GenerateHeatmap: see
        /// <see cref="AnalysisModuleWithResults{T}.RunGeneration"/>.</summary>
        protected internal abstract IEnumerator GenerationOf(TParameters parameters);

        /// <summary>What the card of a result tells, as the parameters it was generated with describe it.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        protected internal abstract ResultCard CardOf(TResult result, Func<Guid, string> nameOf);

        /// <summary>
        /// The first input missing to generate, as what to do, for the user, or null: generating waits for it, the
        /// button telling why. That of the parameters (see <see cref="IAnalysisParameters.MissingInput"/>), which the
        /// generation checks again once started; an analysis adds what only its options or its module tell.
        /// </summary>
        protected internal virtual string MissingInput(TParameters parameters) => parameters.MissingInput(player.Record);

        /// <summary>Updates its options every fixed frame once the record is loaded, after Generate is enabled or not,
        /// e.g. a field telling what the time range holds.</summary>
        protected internal virtual void RefreshOptions(ulong startTime, ulong endTime)
        {
        }

        /// <summary>Adds to the notes of a result's card what only this analysis tells, before its warnings.</summary>
        protected internal virtual void AddNotes(VisualElement notes, TResult result)
        {
        }

        // The built-in analyses come first in the Window menu, in the order they always had; the others after them,
        // by title.
        internal virtual int Order => int.MaxValue;

        int IPanelAnalysis.Order => Order;

        AnalysisPanel IPanelAnalysis.CreatePanel(Player.Player player)
        {
            this.player = player;
            return new AnalysisPanel<TResult, TParameters>(this);
        }
    }

    /// <summary>What <see cref="Analyses"/> needs of an <see cref="AnalysisModule{TResult,TParameters}"/>, whatever its
    /// results and parameters.</summary>
    internal interface IPanelAnalysis
    {
        string Title { get; }

        int Order { get; }

        /// <summary>Sets it up to analyse the records <paramref name="player"/> replays, and builds its panel.
        /// </summary>
        AnalysisPanel CreatePanel(Player.Player player);
    }
}
