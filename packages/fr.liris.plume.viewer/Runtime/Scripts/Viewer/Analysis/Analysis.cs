using System;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;

namespace PLUME.Viewer.Analysis
{
    /// <summary>Where the last generation of an analysis is, as its panel shows it.</summary>
    public enum AnalysisStatus
    {
        Idle,
        Generating,
        Done,
        Failed,
        Cancelled
    }

    /// <summary>
    /// An analysis of the viewer, a plain class declared in one place: its <see cref="Title"/>, its parameters, the
    /// result it fills and the card of its results. It computes: <see cref="Generate(TParameters)"/> makes a result
    /// from a copy of the parameters. The viewer does the rest: it finds every public one in the assemblies loaded,
    /// the viewer's and its addons' (see <see cref="Analyses"/>), creates it once the main window opens and gives it a
    /// panel kind, a Window menu entry, and a panel with a field per parameter, the time range, Generate, the progress
    /// and Cancel, then its results. It runs each generation, filling the state of the run around it
    /// (<see cref="Status"/>, <see cref="Progress"/>, <see cref="Error"/>), one at a time.
    /// </summary>
    /// <typeparam name="TParameters">The parameters of a generation: the panel's fields (see
    /// <see cref="AnalysisParameters"/>).</typeparam>
    /// <typeparam name="TResult">The results it generates.</typeparam>
    public abstract class Analysis<TParameters, TResult> : IPanelAnalysis
        where TParameters : AnalysisParameters, new() where TResult : AnalysisModuleResult
    {
        // The player of the record analysed, set as its panel is created.
        internal Player.Player player;

        // What the generation running asks of the record, which cancelling it stops.
        private RecordQueries _running;

        private float _progress;

        /// <summary>Its name, that of its panel and of its Window menu entry, which saved layouts know it by.</summary>
        public abstract string Title { get; }

        /// <summary>Where its last generation is: generating, done, failed (see <see cref="Error"/>) or cancelled;
        /// idle once the inputs changed since.</summary>
        public AnalysisStatus Status { get; private set; }

        /// <summary>How much of the generation running is done, from 0 to 1.</summary>
        public float Progress
        {
            get => _progress;
            internal set
            {
                _progress = value;
                if (GeneratingResult != null)
                    GeneratingResult.Progress = value;
            }
        }

        /// <summary>Why the last generation failed, for the user, or null.</summary>
        public string Error { get; private set; }

        /// <summary>The result being generated, shown as it fills; null while none is.</summary>
        internal TResult GeneratingResult { get; private set; }

        /// <summary>Raised once a generation started filling <see cref="GeneratingResult"/>, and once it ended: the
        /// result is then added to its <see cref="AnalysisResults{TParameters,TResult}"/> if it is
        /// <see cref="AnalysisStatus.Done"/>, else discarded right after.</summary>
        internal event Action GeneratingResultChanged;

        /// <summary>The record loaded, null while none is.</summary>
        protected Record Record => player != null ? player.Record : null;

        /// <summary>An empty result of a generation with these parameters, shown as <see cref="Fill"/> fills it.
        /// </summary>
        protected abstract TResult NewResult(TParameters parameters);

        /// <summary>
        /// Fills <paramref name="result"/> over its time range, asking the record through the parameters'
        /// <see cref="AnalysisParameters.Queries"/>, or ends with <see cref="FailGeneration"/>. Its views draw what
        /// was added at every frame it awaits, e.g. as the frames are replayed.
        /// </summary>
        protected abstract Task Fill(TResult result, TParameters parameters);

        /// <summary>What the card of a result tells, as the parameters it was generated with describe it.</summary>
        /// <param name="nameOf">The name the hierarchy shows of an object.</param>
        protected internal abstract ResultCard CardOf(TResult result, Func<Guid, string> nameOf);

        /// <summary>
        /// The first input missing to generate, as what to do, for the user, or null: generating waits for it, the
        /// button telling why, and a generation started without it fails with it. A value the parameters' OnValidate
        /// rejects, else one left empty (see <see cref="AnalysisParameters"/>); an analysis adds what only its record
        /// or its module tell.
        /// </summary>
        protected internal virtual string MissingInput(TParameters parameters) => parameters.MissingInput();

        /// <summary>Warns of a result left empty, e.g. "No heat on any receiver.": it is kept with the warning, on its
        /// card and in its viewports.</summary>
        protected virtual string EmptyWarning(TParameters parameters) => "Nothing found in this time range.";

        /// <summary>
        /// Sets up what its parameters' fields can't do alone, once the record is loaded, e.g. fields shared with a
        /// visualizer, or a control of its own placed by its layout: each field is named after its parameter.
        /// </summary>
        protected internal virtual void SetUpOptions(VisualElement options)
        {
        }

        /// <summary>Updates its options every fixed frame once the record is loaded, after Generate is enabled or not,
        /// e.g. a field telling what the time range holds, or the parameters a control of its own sets.</summary>
        /// <param name="parameters">Those the panel's fields are set to.</param>
        protected internal virtual void RefreshOptions(TParameters parameters, ulong startTime, ulong endTime)
        {
        }

        /// <summary>Adds to the notes of a result's card what only this analysis tells, before its warnings.</summary>
        protected internal virtual void AddNotes(VisualElement notes, TResult result)
        {
        }

        /// <summary>
        /// Ends the generation running without a result, for a reason the user can act on (e.g. no gaze samples),
        /// shown in the analysis' panel: nothing after it runs.
        /// </summary>
        protected void FailGeneration(string message) => throw new GenerationFailure(message);

        /// <summary>
        /// Generates a result with these parameters over the time range of their
        /// <see cref="AnalysisParameters.Queries"/>: begun empty (see <see cref="NewResult"/>), filled (see
        /// <see cref="Fill"/>), then warned of if it is left empty. Throws what fails it, an
        /// <see cref="OperationCanceledException"/> once it is cancelled.
        /// </summary>
        public Task<TResult> Generate(TParameters parameters) => Generate(parameters, null);

        // Tells begun the result as soon as it is begun, for the viewer to show it as it fills.
        private async Task<TResult> Generate(TParameters parameters, Action<TResult> begun)
        {
            var result = NewResult(parameters);
            result.StartTime = parameters.Queries.Start;
            result.EndTime = parameters.Queries.End;
            begun?.Invoke(result);

            await Fill(result, parameters);

            result.NotifyValuesAdded();
            if (result.IsEmpty)
                result.AddWarning(EmptyWarning(parameters));
            return result;
        }

        /// <summary>
        /// Generates as the viewer does, with these parameters, a copy the panel's fields no longer change, over the time
        /// range of <paramref name="queries"/>, the state of the run filled around <see cref="Generate(TParameters)"/>,
        /// however it ends: done, failed with <see cref="FailGeneration"/>, cancelled (see
        /// <see cref="CancelGeneration"/>), or failed with an unexpected exception, reported once as a warning. The
        /// inputs are checked again first, as they may have changed since Generate was offered. The result is shown as
        /// it fills, its views told it changed at every frame (see <see cref="AnalysisModuleResult.Version"/>), then
        /// added once done, else discarded.
        /// </summary>
        internal async Task Run(TParameters parameters, RecordQueries queries)
        {
            Status = AnalysisStatus.Generating;
            Progress = 0;
            Error = null;
            _running = queries;
            if (player != null)
                player.IsAnalysisGenerating = true;

            try
            {
                if (MissingInput(parameters) is { } missing)
                    FailGeneration(missing);

                parameters.Queries = queries;
                var generating = Generate(parameters, Begin);
                if (!generating.IsCompleted)
                    ResumeEveryFrame(generating).Forget();

                await generating;
                Status = AnalysisStatus.Done;
            }
            catch (OperationCanceledException)
            {
                Status = AnalysisStatus.Cancelled;
            }
            catch (GenerationFailure failure)
            {
                Status = AnalysisStatus.Failed;
                Error = failure.Message;
            }
            catch (Exception e)
            {
                // A bug: reported for it to be fixed, while the viewer goes on as before the generation.
                Debug.LogWarning($"{GetType().Name}: the generation failed (internal error) and was cancelled.\n{e}");
                Status = AnalysisStatus.Failed;
                Error = "Generation failed because of an internal error. Details are in the log.";
            }

            End(queries);
        }

        /// <summary>Goes on with the generation running, at the next frame of the viewer: see
        /// <see cref="RecordQueries.Resume"/>. Its result is drawn again with what it added.</summary>
        internal void Resume()
        {
            _running?.Resume();
            GeneratingResult?.NotifyValuesAdded();
        }

        /// <summary>Stops the generation running: the viewer is left as it was before it.</summary>
        public void CancelGeneration() => _running?.Cancel();

        /// <summary>Forgets how the last generation ended, e.g. once the inputs changed.</summary>
        internal void ClearGenerationMessage()
        {
            if (Status == AnalysisStatus.Generating)
                return;

            Status = AnalysisStatus.Idle;
            Error = null;
        }

        // Once per frame of the viewer, until the generation ends.
        private async UniTaskVoid ResumeEveryFrame(Task generating)
        {
            await UniTask.Yield();
            while (!generating.IsCompleted)
            {
                Resume();
                await UniTask.Yield();
            }
        }

        // Shows the result while the generation fills it, as GeneratingResult.
        private void Begin(TResult result)
        {
            GeneratingResult = result;
            result.Progress = Progress;
            GeneratingResultChanged?.Invoke();
        }

        // Once per generation, whichever way it ended: its replay disposed, which hands the scene back to the main
        // replay, then its result kept or discarded.
        private void End(RecordQueries queries)
        {
            try
            {
                queries.Dispose();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"{GetType().Name}: releasing the generation failed (internal error).\n{e}");
            }

            _running = null;
            if (player != null)
                player.IsAnalysisGenerating = false;
            EndResult(Status == AnalysisStatus.Done);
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

        /// <summary>Its place in the Window menu, lowest first, then by title. The built-in analyses are 0 to 3, to come
        /// first in the order they always had; the others come after them by default.</summary>
        protected virtual int Order => int.MaxValue;

        int IPanelAnalysis.Order => Order;

        AnalysisPanel IPanelAnalysis.CreatePanel(Player.Player player)
        {
            this.player = player;
            return new AnalysisPanel<TParameters, TResult>(this);
        }

        // Thrown by FailGeneration, for the generation to stop wherever it is.
        private sealed class GenerationFailure : Exception
        {
            public GenerationFailure(string message) : base(message)
            {
            }
        }
    }

    /// <summary>What <see cref="Analyses"/> needs of an <see cref="Analysis{TParameters,TResult}"/>, whatever its
    /// parameters and results.</summary>
    internal interface IPanelAnalysis
    {
        string Title { get; }

        int Order { get; }

        /// <summary>Sets it up to analyse the records <paramref name="player"/> replays, and builds its panel.
        /// </summary>
        AnalysisPanel CreatePanel(Player.Player player);
    }
}
